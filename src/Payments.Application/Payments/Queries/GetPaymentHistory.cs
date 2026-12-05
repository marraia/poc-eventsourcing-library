using Marraia.EventSourcing.History;
using Payments.Application.Payments.History;
using HistoryEntry = Payments.Application.Payments.History.HistoryEntry;

namespace Payments.Application.Payments.Queries;

public sealed record PaymentHistoryResponse(
    Guid PaymentId,
    Guid CustomerId,
    int CurrentVersion,
    bool IsDeleted,
    IReadOnlyList<HistoryEntry> Entries);

/// <summary>Cada versão do pagamento: o que mudou (de → para), quando, quem, de onde e por quê.</summary>
public sealed class GetPaymentHistoryHandler(IEventHistory<PaymentState, Guid> histories)
{
    public async Task<PaymentHistoryResponse> HandleAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var history = await PaymentHistoryMapping.LoadAsync(histories, paymentId, cancellationToken);
        return new PaymentHistoryResponse(paymentId, history.Current.State!.CustomerId, (int)history.Current.Version,
            history.Current.IsDeleted, PaymentHistoryMapping.Entries(history));
    }
}
