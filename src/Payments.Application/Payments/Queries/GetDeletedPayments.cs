using Marraia.EventSourcing.Events;
using Marraia.EventSourcing.History;
using Payments.Application.Payments.History;

namespace Payments.Application.Payments.Queries;

/// <summary>Pagamento excluído (apagado da tabela), reconstruído do histórico, com quem excluiu, quando e por quê.</summary>
public sealed record DeletedPaymentResponse(
    PaymentResponse Payment,
    DateTimeOffset DeletedAt,
    string DeletedBy,
    string? Reason,
    string Source);

public sealed class GetDeletedPaymentsHandler(IEventHistory<PaymentState, Guid> histories)
{
    public async Task<IReadOnlyList<DeletedPaymentResponse>> HandleAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var deleted = await histories.GetDeletedAsync(customerId.ToString(), cancellationToken);
        return deleted
            .Select(h =>
            {
                var deletion = h.Entries.Last(e => e.Kind == ChangeKind.Deleted);
                return new DeletedPaymentResponse(PaymentHistoryMapping.Response(h, h.Current),
                    deletion.OccurredAt, deletion.PerformedBy, deletion.Reason, deletion.Source);
            })
            .OrderByDescending(d => d.DeletedAt)
            .ToList();
    }
}
