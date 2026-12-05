using Marraia.EventSourcing;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Domain.Payments;
using Payments.Domain.Payments.Events;

namespace Payments.Application.Payments.Commands;

public sealed record AmendPaymentCommand(
    Guid PaymentId,
    int? ExpectedVersion,
    decimal Amount,
    string Currency,
    DateOnly PaymentDate,
    PaymentMethod Method,
    string? Description,
    string? Reason);

/// <summary>
/// Alteração no estilo B: o sistema grava a tabela; a biblioteca registra o evento na mesma transação.
/// </summary>
public sealed class AmendPaymentHandler(IUnitOfWork unitOfWork, IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal)
{
    public async Task<PaymentCommandResult> HandleAsync(AmendPaymentCommand command, CancellationToken cancellationToken)
    {
        var requested = PaymentDetails.Create(command.Amount, command.Currency, command.PaymentDate, command.Method, command.Description);

        // 1. Se o legado mexeu na linha, registra isso antes (origem "legacy"), numa transação própria: fica no histórico
        //    mesmo que este comando termine em conflito, e não se mistura com esta alteração.
        var version = await journal.SyncAsync(command.PaymentId, cancellationToken);

        using var transaction = unitOfWork.Begin();
        var current = await payments.GetAsync(command.PaymentId, cancellationToken)
            ?? throw new NotFoundException($"Pagamento {command.PaymentId} não encontrado (ou excluído: restaure-o antes de alterar).");

        // 2. Quem estava vendo uma versão antiga (inclusive por causa do legado) recebe 409.
        if (command.ExpectedVersion is { } expected && expected != version)
            throw new ConcurrencyException("payment", command.PaymentId.ToString(), expected, version ?? 0);

        // 3. Regras do sistema, a gravação na tabela e o evento.
        PaymentRules.EnsureChanged(current.Details, requested);
        await payments.UpdateAsync(command.PaymentId, requested, cancellationToken);
        var newVersion = await journal.RecordAsync(command.PaymentId,
            new PaymentAmended(PaymentRules.NormalizeReason(command.Reason)), version, cancellationToken);

        transaction.Commit();
        return new PaymentCommandResult(command.PaymentId, (int)newVersion);
    }
}
