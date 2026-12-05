using Marraia.EventSourcing;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Domain.Abstractions;
using Payments.Domain.Payments;
using Payments.Domain.Payments.Events;

namespace Payments.Application.Payments.Commands;

public sealed record RestorePaymentCommand(Guid PaymentId, int? ExpectedVersion, string? Reason);

/// <summary>
/// Restauração: a linha foi apagada da tabela, então ela é recriada a partir da última cópia guardada no histórico
/// (inclusive colunas que o histórico não mostra, como cost_center).
/// </summary>
public sealed class RestorePaymentHandler(IUnitOfWork unitOfWork, IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal)
{
    public async Task<PaymentCommandResult> HandleAsync(RestorePaymentCommand command, CancellationToken cancellationToken)
    {
        // Mudança do legado registrada antes, numa transação própria (veja AmendPaymentHandler).
        var version = await journal.SyncAsync(command.PaymentId, cancellationToken)
            ?? throw new NotFoundException($"Pagamento {command.PaymentId} não encontrado.");

        using var transaction = unitOfWork.Begin();
        if (await payments.GetAsync(command.PaymentId, cancellationToken) is not null)
            throw new DomainException("Somente pagamentos excluídos podem ser restaurados.");
        if (command.ExpectedVersion is { } expected && expected != version)
            throw new ConcurrencyException("payment", command.PaymentId.ToString(), expected, version);

        var newVersion = await journal.RestoreRowAsync(command.PaymentId,
            new PaymentRestored(PaymentRules.NormalizeReason(command.Reason)), version, cancellationToken);

        transaction.Commit();
        return new PaymentCommandResult(command.PaymentId, (int)newVersion);
    }
}
