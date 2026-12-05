using Marraia.EventSourcing.Events;
using Marraia.EventSourcing.History;
using Payments.Application.Abstractions;

namespace Payments.Application.Payments.History;

public enum ChangeType { Registered, Amended, Deleted, Restored, Imported }

/// <summary>Uma linha do histórico no formato da API (o frontend usa este contrato).</summary>
public sealed record HistoryEntry(
    Guid PaymentId,
    int Version,
    ChangeType ChangeType,
    string Source,
    DateTimeOffset OccurredAt,
    string PerformedBy,
    string? Reason,
    IReadOnlyList<FieldChange> Changes);

/// <summary>Converte o histórico da biblioteca para os contratos da API.</summary>
internal static class PaymentHistoryMapping
{
    public static IReadOnlyList<HistoryEntry> Entries(EntityHistory<PaymentState> history) =>
        history.Entries.Select(e => new HistoryEntry(
            Guid.Parse(e.StreamId), (int)e.Version, ToChangeType(e.Kind), e.Source, e.OccurredAt, e.PerformedBy, e.Reason, e.Changes))
        .ToList();

    public static PaymentResponse Response(EntityHistory<PaymentState> history, VersionedState<PaymentState> version) =>
        PaymentResponse.From(version.State!, version.Version, version.IsDeleted);

    public static VersionedState<PaymentState> AtVersion(EntityHistory<PaymentState> history, long version) =>
        version >= 1 && version <= history.Versions.Count
            ? history.AtVersion(version)
            : throw new NotFoundException(
                $"A versão {version} não existe para o pagamento {history.StreamId}. Versões disponíveis: 1 a {history.Versions.Count}.");

    public static async Task<EntityHistory<PaymentState>> LoadAsync(IEventHistory<PaymentState, Guid> histories, Guid paymentId, CancellationToken ct) =>
        await histories.GetAsync(paymentId, ct) ?? throw new NotFoundException($"Pagamento {paymentId} não encontrado.");

    private static ChangeType ToChangeType(ChangeKind kind) => kind switch
    {
        ChangeKind.Created => ChangeType.Registered,
        ChangeKind.Deleted => ChangeType.Deleted,
        ChangeKind.Restored => ChangeType.Restored,
        ChangeKind.Imported => ChangeType.Imported,
        _ => ChangeType.Amended,
    };
}
