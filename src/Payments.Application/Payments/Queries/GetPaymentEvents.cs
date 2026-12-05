using System.Text.Json;
using Marraia.EventSourcing.History;
using Payments.Application.Payments.History;

namespace Payments.Application.Payments.Queries;

public sealed record RawEventMetadata(DateTimeOffset OccurredAt, string PerformedBy, string CorrelationId, string Source);

/// <summary>
/// Evento exatamente como está gravado (payload e cópia da linha). <c>Position</c> = 0: ainda na outbox, a caminho
/// do event store em outro banco.
/// </summary>
public sealed record RawEventResponse(
    long Position,
    Guid EventId,
    Guid StreamId,
    int Version,
    string EventType,
    JsonElement Data,
    RawEventMetadata Metadata,
    IReadOnlyDictionary<string, string?>? RowImage);

/// <summary>Visão "por baixo do capô": os eventos crus de um pagamento, para estudo e depuração.</summary>
public sealed class GetPaymentEventsHandler(IEventHistory<PaymentState, Guid> histories)
{
    public async Task<IReadOnlyList<RawEventResponse>> HandleAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var history = await PaymentHistoryMapping.LoadAsync(histories, paymentId, cancellationToken);
        return history.Events
            .Select(e => new RawEventResponse(e.Position, e.EventId, paymentId, (int)e.Version, e.EventType,
                JsonDocument.Parse(e.RawData).RootElement.Clone(),
                new RawEventMetadata(e.Metadata.OccurredAt, e.Metadata.PerformedBy, e.Metadata.CorrelationId, e.Metadata.Source),
                e.RowImage))
            .ToList();
    }
}
