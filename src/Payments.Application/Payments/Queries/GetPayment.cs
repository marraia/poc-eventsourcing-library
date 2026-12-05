using Marraia.EventSourcing.History;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Application.Payments.History;

namespace Payments.Application.Payments.Queries;

/// <summary>
/// Estado atual: da tabela payments. Se a linha não existe mais (excluída), o último estado vem do histórico.
/// Com <c>atVersion</c>, o estado numa versão passada (viagem no tempo).
/// </summary>
public sealed class GetPaymentHandler(IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal, IEventHistory<PaymentState, Guid> histories)
{
    public async Task<PaymentResponse> HandleAsync(Guid paymentId, int? atVersion, CancellationToken cancellationToken)
    {
        if (atVersion is { } version)
        {
            var history = await PaymentHistoryMapping.LoadAsync(histories, paymentId, cancellationToken);
            return PaymentHistoryMapping.Response(history, PaymentHistoryMapping.AtVersion(history, version));
        }

        if (await payments.GetAsync(paymentId, cancellationToken) is { } current)
        {
            var versions = await journal.GetVersionsAsync([paymentId], cancellationToken);
            return PaymentResponse.From(current, versions.GetValueOrDefault(paymentId), isDeleted: false);
        }

        var deleted = await PaymentHistoryMapping.LoadAsync(histories, paymentId, cancellationToken);
        return PaymentHistoryMapping.Response(deleted, deleted.Current);
    }
}
