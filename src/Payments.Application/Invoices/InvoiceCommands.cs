using Marraia.EventSourcing;
using Marraia.EventSourcing.Events;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Domain.Abstractions;
using Payments.Domain.Invoices;

namespace Payments.Application.Invoices;

public sealed record IssueInvoiceCommand(Guid CustomerId, decimal Total, DateOnly DueDate);
public sealed record AmendInvoiceCommand(long InvoiceId, int? ExpectedVersion, decimal Total, DateOnly DueDate, string? Reason);
public sealed record InvoiceActionCommand(long InvoiceId, int? ExpectedVersion, string? Reason);
public sealed record InvoiceCommandResult(long InvoiceId, int Version);

/// <summary>
/// Os comandos da fatura, no mesmo padrão dos de pagamento: o sistema grava a tabela invoices e chama
/// <see cref="IEventJournal{TState,TKey}.RecordAsync"/> na mesma transação. O journal injetado é o da tabela
/// invoices (<c>IEventJournal&lt;InvoiceState, long&gt;</c>), separado do de payments.
/// </summary>
public sealed class InvoiceCommands(IUnitOfWork unitOfWork, IInvoicesTable invoices, IEventJournal<InvoiceState, long> journal)
{
    /// <summary>Chave AUTO_INCREMENT: grava a linha, pega o id gerado e registra o evento com ele, na mesma transação.</summary>
    public async Task<InvoiceCommandResult> IssueAsync(IssueInvoiceCommand command, CancellationToken ct)
    {
        var total = InvoiceRules.ValidTotal(command.Total);
        using var transaction = unitOfWork.Begin();
        var number = $"NF-{DateTime.UtcNow:yyyy}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var id = await invoices.InsertAsync(command.CustomerId, number, total, command.DueDate, ct);
        var version = await journal.RecordAsync(id, new InvoiceIssued(), cancellationToken: ct);
        transaction.Commit();
        return new InvoiceCommandResult(id, (int)version);
    }

    public Task<InvoiceCommandResult> AmendAsync(AmendInvoiceCommand command, CancellationToken ct) =>
        ChangeAsync(command.InvoiceId, command.ExpectedVersion, ct, async current =>
        {
            InvoiceRules.EnsureOpen(current.Status, "alteradas");
            var total = InvoiceRules.ValidTotal(command.Total);
            if (total == current.Total && command.DueDate == current.DueDate)
                throw new DomainException("Nada mudou: informe um total ou um vencimento diferente.");
            await invoices.UpdateAsync(current.InvoiceId, total, command.DueDate, current.Status, ct);
            return new InvoiceAmended(string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim());
        });

    public Task<InvoiceCommandResult> PayAsync(InvoiceActionCommand command, CancellationToken ct) =>
        ChangeAsync(command.InvoiceId, command.ExpectedVersion, ct, async current =>
        {
            InvoiceRules.EnsureOpen(current.Status, "pagas");
            await invoices.UpdateAsync(current.InvoiceId, current.Total, current.DueDate, InvoiceStatus.Paid, ct);
            return new InvoicePaid();
        });

    public Task<InvoiceCommandResult> CancelAsync(InvoiceActionCommand command, CancellationToken ct) =>
        ChangeAsync(command.InvoiceId, command.ExpectedVersion, ct, async current =>
        {
            InvoiceRules.EnsureOpen(current.Status, "canceladas");
            var reason = InvoiceRules.RequireReason(command.Reason, "cancelar");
            await invoices.UpdateAsync(current.InvoiceId, current.Total, current.DueDate, InvoiceStatus.Cancelled, ct);
            return new InvoiceCancelled(reason);
        });

    /// <summary>Exclusão física: o evento vem ANTES do DELETE, para a biblioteca guardar a cópia da linha.</summary>
    public Task<InvoiceCommandResult> DeleteAsync(InvoiceActionCommand command, CancellationToken ct) =>
        ChangeAsync(command.InvoiceId, command.ExpectedVersion, ct, current =>
            Task.FromResult<IDomainEvent>(new InvoiceDeleted(InvoiceRules.RequireReason(command.Reason, "excluir"))),
            after: (id, ct2) => invoices.DeleteAsync(id, ct2));

    /// <summary>Recria a linha com o MESMO id (inclusive notes), a partir da cópia guardada no histórico.</summary>
    public async Task<InvoiceCommandResult> RestoreAsync(InvoiceActionCommand command, CancellationToken ct)
    {
        var version = await journal.SyncAsync(command.InvoiceId, ct)
            ?? throw new NotFoundException($"Fatura {command.InvoiceId} não encontrada.");
        using var transaction = unitOfWork.Begin();
        if (await invoices.GetAsync(command.InvoiceId, ct) is not null)
            throw new DomainException("Somente faturas excluídas podem ser restauradas.");
        CheckVersion(command.InvoiceId, command.ExpectedVersion, version);
        var reason = string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim();
        var newVersion = await journal.RestoreRowAsync(command.InvoiceId, new InvoiceRestored(reason), version, ct);
        transaction.Commit();
        return new InvoiceCommandResult(command.InvoiceId, (int)newVersion);
    }

    private async Task<InvoiceCommandResult> ChangeAsync(long id, int? expectedVersion, CancellationToken ct,
        Func<InvoiceState, Task<IDomainEvent>> change, Func<long, CancellationToken, Task>? after = null)
    {
        // Mudança do legado registrada antes, numa transação própria (veja AmendPaymentHandler).
        var version = await journal.SyncAsync(id, ct);
        using var transaction = unitOfWork.Begin();
        var current = await invoices.GetAsync(id, ct)
            ?? throw new NotFoundException($"Fatura {id} não encontrada (ou excluída: restaure-a antes).");
        CheckVersion(id, expectedVersion, version ?? 0);
        var @event = await change(current);
        var newVersion = await journal.RecordAsync(id, @event, version, ct);
        if (after is not null) await after(id, ct);
        transaction.Commit();
        return new InvoiceCommandResult(id, (int)newVersion);
    }

    private static void CheckVersion(long id, int? expected, long actual)
    {
        if (expected is { } e && e != actual)
            throw new ConcurrencyException("invoice", id.ToString(System.Globalization.CultureInfo.InvariantCulture), e, actual);
    }
}
