using Marraia.EventSourcing;
using Marraia.EventSourcing.Journal;
using Marraia.EventSourcing.Metadata;
using Payments.Application.Invoices;
using Payments.Application.Payments.History;
using Payments.Domain.Invoices;

namespace Payments.IntegrationTests;

/// <summary>
/// A segunda tabela no mesmo event store: invoices, com chave BIGINT AUTO_INCREMENT. Mesmo padrão de payments
/// (repositório + RecordAsync na mesma transação), com o journal IEventJournal&lt;InvoiceState, long&gt;.
/// </summary>
[Collection(nameof(MySqlCollection))]
public sealed class InvoicesOnMySqlTests(MySqlFixture db)
{
    private readonly Guid _customerId = Guid.NewGuid();
    private static readonly CancellationToken Ct = CancellationToken.None;

    private Task<T> Commands<T>(Func<InvoiceCommands, Task<T>> action) => db.RunAsync(action);

    private async Task<long> IssueAsync(decimal total = 500m)
    {
        using var _ = EventContextScope.Begin("maria");
        return (await Commands(c => c.IssueAsync(new IssueInvoiceCommand(_customerId, total, new DateOnly(2026, 12, 10)), Ct))).InvoiceId;
    }

    private Task<InvoiceHistoryResponse> HistoryAsync(long id) => db.RunAsync<InvoiceQueries, InvoiceHistoryResponse>(q => q.HistoryAsync(id, Ct));

    [Fact]
    public async Task Issue_uses_the_auto_increment_id_as_the_stream_and_the_history_follows_each_change()
    {
        var id = await IssueAsync(500m);
        Assert.True(id > 0);

        using (EventContextScope.Begin("joao"))
            await Commands(c => c.AmendAsync(new AmendInvoiceCommand(id, 1, 550m, new DateOnly(2026, 12, 15), "juros"), Ct));
        await Commands(c => c.PayAsync(new InvoiceActionCommand(id, 2, null), Ct));

        var history = await HistoryAsync(id);
        Assert.Equal(["invoice-issued", "invoice-amended", "invoice-paid"], history.Entries.Select(e => e.EventType));
        Assert.Equal(["maria", "joao"], history.Entries.Select(e => e.PerformedBy).Take(2));
        Assert.Contains(history.Entries[1].Changes, c => c.Field == "total" && Equals(c.To, 550m));
        Assert.Contains(history.Entries[2].Changes, c => c.Field == "status" && $"{c.From}" == "Open" && $"{c.To}" == "Paid");
        Assert.Equal(InvoiceStatus.Paid, history.Current.Status);
        Assert.Equal("Paid", await db.ScalarAsync<string>("SELECT status FROM invoices WHERE invoice_id = @id", new { id }));
    }

    [Fact]
    public async Task Delete_and_restore_bring_back_the_same_id_with_the_unmapped_column()
    {
        var id = await IssueAsync();
        await db.LegacySqlAsync("UPDATE invoices SET notes = 'nota do legado' WHERE invoice_id = @id", new { id });

        await Commands(c => c.DeleteAsync(new InvoiceActionCommand(id, null, "emitida errada"), Ct));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM invoices WHERE invoice_id = @id", new { id }));
        var listed = await db.RunAsync<InvoiceQueries, IReadOnlyList<InvoiceResponse>>(q => q.ListAsync(_customerId, true, Ct));
        Assert.True(listed.Single(i => i.InvoiceId == id).IsDeleted);

        await Commands(c => c.RestoreAsync(new InvoiceActionCommand(id, null, "engano"), Ct));
        Assert.Equal("nota do legado", await db.ScalarAsync<string>("SELECT notes FROM invoices WHERE invoice_id = @id", new { id }));
        Assert.Equal([ChangeType.Registered, ChangeType.Deleted, ChangeType.Restored],
            (await HistoryAsync(id)).Entries.Select(e => e.ChangeType));
    }

    [Fact]
    public async Task Both_tables_share_the_event_store_separated_by_stream_type()
    {
        var id = await IssueAsync();
        var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("invoice", await db.ScalarAsync<string>("SELECT stream_type FROM es_streams WHERE stream_id = @key", new { key }));
        Assert.Equal(["invoice", "payment"], (await db.RunAsync<IEnumerable<IExternalChangeCapture>, IEnumerable<IExternalChangeCapture>>(
            c => Task.FromResult(c))).Select(c => c.StreamType).Order());
    }

    [Fact]
    public async Task Legacy_change_on_invoices_is_recorded_and_stale_version_gets_409()
    {
        var id = await IssueAsync(100m);
        await db.LegacySqlAsync("UPDATE invoices SET total = 120.00 WHERE invoice_id = @id", new { id });

        await Assert.ThrowsAsync<ConcurrencyException>(() =>
            Commands(c => c.AmendAsync(new AmendInvoiceCommand(id, 1, 130m, new DateOnly(2026, 12, 10), null), Ct)));

        var history = await HistoryAsync(id);
        Assert.Equal("legacy", history.Entries[1].Source);
        Assert.Contains(history.Entries[1].Changes, c => c.Field == "total" && Equals(c.From, 100m) && Equals(c.To, 120m));
    }
}
