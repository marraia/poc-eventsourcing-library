using Marraia.EventSourcing;
using Marraia.EventSourcing.History;
using Payments.Application.Payments.History;
using HistoryEntry = Payments.Application.Payments.History.HistoryEntry;

namespace Payments.Application.Payments.Queries;

public sealed record AuditSummary(
    int PaymentsAffected,
    int Registered,
    int Amended,
    int Deleted,
    int Restored,
    int Imported,
    int OutsideSystem);

public sealed record CustomerAuditTrailResponse(
    Guid CustomerId,
    DateTimeOffset? From,
    DateTimeOffset? To,
    AuditSummary Summary,
    IReadOnlyList<HistoryEntry> Entries);

/// <summary>Tudo o que aconteceu com os pagamentos do cliente, em ordem cronológica, com o diff de cada operação.</summary>
public sealed class GetCustomerAuditTrailHandler(IEventHistory<PaymentState, Guid> histories)
{
    public async Task<CustomerAuditTrailResponse> HandleAsync(
        Guid customerId, DateTimeOffset? from, DateTimeOffset? to, ChangeType? changeType, CancellationToken cancellationToken)
    {
        // O histórico inteiro de cada pagamento é lido, mesmo fora do período: o diff de uma alteração
        // depende do estado anterior, que pode ter sido gravado antes de "from".
        var all = await histories.GetByPartitionAsync(customerId.ToString(), cancellationToken);

        var entries = all
            .SelectMany(PaymentHistoryMapping.Entries)
            .Where(e => from is null || e.OccurredAt >= from)
            .Where(e => to is null || e.OccurredAt <= to)
            .Where(e => changeType is null || e.ChangeType == changeType)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Version)
            .ToList();

        var summary = new AuditSummary(
            PaymentsAffected: entries.Select(e => e.PaymentId).Distinct().Count(),
            Registered: entries.Count(e => e.ChangeType == ChangeType.Registered),
            Amended: entries.Count(e => e.ChangeType == ChangeType.Amended),
            Deleted: entries.Count(e => e.ChangeType == ChangeType.Deleted),
            Restored: entries.Count(e => e.ChangeType == ChangeType.Restored),
            Imported: entries.Count(e => e.ChangeType == ChangeType.Imported),
            OutsideSystem: entries.Count(e => e.Source == EventSources.Legacy));

        return new CustomerAuditTrailResponse(customerId, from, to, summary, entries);
    }
}
