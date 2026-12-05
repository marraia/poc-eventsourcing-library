using Marraia.EventSourcing.Events;
using Marraia.EventSourcing.History;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Application.Payments.History;
using Payments.Domain.Invoices;

namespace Payments.Application.Invoices;

public sealed record InvoiceResponse(
    long InvoiceId, Guid CustomerId, string Number, decimal Total, DateOnly DueDate, InvoiceStatus Status, int Version, bool IsDeleted)
{
    public static InvoiceResponse From(InvoiceState s, long version, bool isDeleted) =>
        new(s.InvoiceId, s.CustomerId, s.Number, s.Total, s.DueDate, s.Status, (int)version, isDeleted);
}

public sealed record InvoiceHistoryEntry(
    long InvoiceId, int Version, ChangeType ChangeType, string Source, DateTimeOffset OccurredAt, string PerformedBy,
    string? Reason, string EventType, IReadOnlyList<FieldChange> Changes);

public sealed record InvoiceHistoryResponse(
    long InvoiceId, InvoiceResponse Current, IReadOnlyList<InvoiceHistoryEntry> Entries);

/// <summary>
/// Consultas da fatura: as mesmas da biblioteca, agora com <c>IEventHistory&lt;InvoiceState, long&gt;</c>.
/// Ativas vêm da tabela invoices; excluídas e histórico vêm do event store.
/// </summary>
public sealed class InvoiceQueries(IInvoicesTable invoices, IEventJournal<InvoiceState, long> journal, IEventHistory<InvoiceState, long> histories)
{
    public async Task<IReadOnlyList<InvoiceResponse>> ListAsync(Guid customerId, bool includeDeleted, CancellationToken ct)
    {
        var rows = await invoices.ListByCustomerAsync(customerId, ct);
        var versions = await journal.GetVersionsAsync(rows.Select(r => r.InvoiceId).ToList(), ct);
        var result = rows.Select(r => InvoiceResponse.From(r, versions.GetValueOrDefault(r.InvoiceId), isDeleted: false));
        if (includeDeleted)
        {
            var deleted = await histories.GetDeletedAsync(customerId.ToString(), ct);
            result = result.Concat(deleted.Select(h => InvoiceResponse.From(h.Current.State!, h.Current.Version, isDeleted: true)));
        }
        return result.OrderByDescending(i => i.DueDate).ThenByDescending(i => i.InvoiceId).ToList();
    }

    public async Task<InvoiceHistoryResponse> HistoryAsync(long invoiceId, CancellationToken ct)
    {
        var history = await histories.GetAsync(invoiceId, ct) ?? throw new NotFoundException($"Fatura {invoiceId} não encontrada.");
        var entries = history.Entries.Select(e => new InvoiceHistoryEntry(
                invoiceId, (int)e.Version, ToChangeType(e.Kind), e.Source, e.OccurredAt, e.PerformedBy, e.Reason, e.EventType, e.Changes))
            .ToList();
        return new InvoiceHistoryResponse(invoiceId,
            InvoiceResponse.From(history.Current.State!, history.Current.Version, history.Current.IsDeleted), entries);
    }

    private static ChangeType ToChangeType(ChangeKind kind) => kind switch
    {
        ChangeKind.Created => ChangeType.Registered,
        ChangeKind.Deleted => ChangeType.Deleted,
        ChangeKind.Restored => ChangeType.Restored,
        ChangeKind.Imported => ChangeType.Imported,
        _ => ChangeType.Amended,
    };
}
