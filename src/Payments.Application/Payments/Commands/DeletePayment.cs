using Marraia.EventSourcing;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Domain.Payments;
using Payments.Domain.Payments.Events;

namespace Payments.Application.Payments.Commands;

public sealed record DeletePaymentCommand(Guid PaymentId, int? ExpectedVersion, string? Reason);

/// <summary>
/// Exclusão física, como hoje. O evento é registrado ANTES do DELETE (na mesma transação): a biblioteca precisa
/// ler a linha para guardar a cópia que permite restaurar depois.
/// </summary>
public sealed class DeletePaymentHandler(IUnitOfWork unitOfWork, IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal)
{
    public async Task<PaymentCommandResult> HandleAsync(DeletePaymentCommand command, CancellationToken cancellationToken)
    {
        var reason = PaymentRules.RequireDeletionReason(command.Reason);

        // Mudança do legado registrada antes, numa transação própria (veja AmendPaymentHandler).
        var version = await journal.SyncAsync(command.PaymentId, cancellationToken);

        using var transaction = unitOfWork.Begin();
        _ = await payments.GetAsync(command.PaymentId, cancellationToken)
            ?? throw new NotFoundException($"Pagamento {command.PaymentId} não encontrado (ou já excluído).");
        if (command.ExpectedVersion is { } expected && expected != version)
            throw new ConcurrencyException("payment", command.PaymentId.ToString(), expected, version ?? 0);

        var newVersion = await journal.RecordAsync(command.PaymentId, new PaymentDeleted(reason), version, cancellationToken);
        await payments.DeleteAsync(command.PaymentId, cancellationToken);

        transaction.Commit();
        return new PaymentCommandResult(command.PaymentId, (int)newVersion);
    }
}
