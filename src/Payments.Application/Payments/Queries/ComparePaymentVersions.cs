using Marraia.EventSourcing.History;
using Payments.Application.Payments.History;

namespace Payments.Application.Payments.Queries;

public sealed record PaymentComparisonResponse(
    Guid PaymentId,
    int FromVersion,
    int ToVersion,
    PaymentResponse From,
    PaymentResponse To,
    IReadOnlyList<FieldChange> Changes);

/// <summary>Diff entre duas versões quaisquer (não precisam ser consecutivas).</summary>
public sealed class ComparePaymentVersionsHandler(IEventHistory<PaymentState, Guid> histories)
{
    public async Task<PaymentComparisonResponse> HandleAsync(Guid paymentId, int fromVersion, int? toVersion, CancellationToken cancellationToken)
    {
        var history = await PaymentHistoryMapping.LoadAsync(histories, paymentId, cancellationToken);
        var from = PaymentHistoryMapping.AtVersion(history, fromVersion);
        var to = toVersion is { } v ? PaymentHistoryMapping.AtVersion(history, v) : history.Current;

        return new PaymentComparisonResponse(paymentId, (int)from.Version, (int)to.Version,
            PaymentHistoryMapping.Response(history, from), PaymentHistoryMapping.Response(history, to),
            history.Diff(from.Version, to.Version));
    }
}
