using Marraia.EventSourcing;
using Marraia.EventSourcing.History;
using Marraia.EventSourcing.Journal;
using Marraia.EventSourcing.Metadata;
using Payments.Application.Payments;
using Payments.Application.Payments.Commands;
using Payments.Application.Payments.History;
using Payments.Application.Payments.Queries;
using Payments.Domain.Payments;
using HistoryEntry = Payments.Application.Payments.History.HistoryEntry;

namespace Payments.IntegrationTests;

/// <summary>
/// A POC usando a Marraia.EventSourcing no modo Histórico de eventos, estilo B: os handlers gravam a tabela
/// payments com Dapper/Marraia.MySql e chamam RecordAsync na mesma transação do IUnitOfWork.
/// </summary>
[Collection(nameof(MySqlCollection))]
public sealed class PaymentsOnMySqlTests(MySqlFixture db)
{
    private readonly Guid _customerId = Guid.NewGuid();
    private static readonly CancellationToken Ct = CancellationToken.None;

    private async Task<Guid> RegisterAsync(decimal amount = 1500m)
    {
        using var _ = EventContextScope.Begin("maria");
        var result = await db.RunAsync<RegisterPaymentHandler, PaymentCommandResult>(h => h.HandleAsync(
            new RegisterPaymentCommand(_customerId, amount, "BRL", new DateOnly(2026, 11, 5), PaymentMethod.Pix, "Aluguel novembro"), Ct));
        return result.PaymentId;
    }

    private async Task<int> AmendAsync(Guid id, decimal amount, int? expectedVersion = null)
    {
        using var _ = EventContextScope.Begin("joao");
        var result = await db.RunAsync<AmendPaymentHandler, PaymentCommandResult>(h => h.HandleAsync(
            new AmendPaymentCommand(id, expectedVersion, amount, "BRL", new DateOnly(2026, 11, 5), PaymentMethod.Pix, "Aluguel novembro", "correção"), Ct));
        return result.Version;
    }

    private Task<PaymentCommandResult> DeleteAsync(Guid id, string reason) =>
        db.RunAsync<DeletePaymentHandler, PaymentCommandResult>(h => h.HandleAsync(new DeletePaymentCommand(id, null, reason), Ct));

    private Task<PaymentCommandResult> RestoreAsync(Guid id) =>
        db.RunAsync<RestorePaymentHandler, PaymentCommandResult>(h => h.HandleAsync(new RestorePaymentCommand(id, null, "excluído por engano"), Ct));

    private Task<CaptureResult> ReconcileAsync() =>
        db.RunAsync<IEnumerable<IExternalChangeCapture>, CaptureResult>(c => c.First(x => x.StreamType == "payment").ReconcileAsync(Ct));

    private Task<decimal?> AmountInTableAsync(Guid id) =>
        db.ScalarAsync<decimal?>("SELECT amount FROM payments WHERE payment_id = @id", new { id = id.ToString() });

    private async Task<HistoryEntry[]> HistoryAsync(Guid id) =>
        (await db.RunAsync<GetPaymentHistoryHandler, PaymentHistoryResponse>(h => h.HandleAsync(id, Ct))).Entries.ToArray();

    [Fact]
    public async Task Register_writes_the_row_and_the_event_in_the_same_transaction()
    {
        var id = await RegisterAsync(1500m);

        Assert.Equal(1500m, await AmountInTableAsync(id));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM es_events WHERE stream_type = 'payment' AND stream_id = @id", new { id = id.ToString() }));

        var current = await db.RunAsync<GetPaymentHandler, PaymentResponse>(h => h.HandleAsync(id, null, Ct));
        Assert.Equal(1, current.Version);
        var entry = Assert.Single(await HistoryAsync(id));
        Assert.Equal(ChangeType.Registered, entry.ChangeType);
        Assert.Equal("maria", entry.PerformedBy);
    }

    [Fact]
    public async Task Amend_updates_the_table_immediately_and_the_history_shows_the_diff()
    {
        var id = await RegisterAsync(1500m);
        Assert.Equal(2, await AmendAsync(id, 1550m, expectedVersion: 1));

        Assert.Equal(1550m, await AmountInTableAsync(id));
        var change = (await HistoryAsync(id))[^1];
        Assert.Equal(new FieldChange("amount", 1500m, 1550m), Assert.Single(change.Changes));
        Assert.Equal("joao", change.PerformedBy);
        Assert.Equal("correção", change.Reason);

        var compare = await db.RunAsync<ComparePaymentVersionsHandler, PaymentComparisonResponse>(h => h.HandleAsync(id, 1, null, Ct));
        Assert.Equal(1500m, compare.From.Amount);
        Assert.Equal(1550m, compare.To.Amount);
    }

    [Fact]
    public async Task Delete_is_physical_and_restore_recreates_the_identical_row_from_the_history()
    {
        var id = await RegisterAsync();
        // Coluna que só o legado usa (o domínio não conhece): precisa sobreviver ao excluir + restaurar.
        await db.LegacySqlAsync("UPDATE payments SET cost_center = 'CC-999' WHERE payment_id = @id", new { id = id.ToString() });

        await DeleteAsync(id, "lançado em duplicidade");

        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM payments WHERE payment_id = @id", new { id = id.ToString() }));
        var deleted = Assert.Single(await db.RunAsync<GetDeletedPaymentsHandler, IReadOnlyList<DeletedPaymentResponse>>(h => h.HandleAsync(_customerId, Ct)));
        Assert.Equal("lançado em duplicidade", deleted.Reason);
        Assert.Empty(await db.RunAsync<GetCustomerPaymentsHandler, IReadOnlyList<PaymentResponse>>(h => h.HandleAsync(_customerId, false, Ct)));

        await RestoreAsync(id);

        Assert.Equal("CC-999", await db.ScalarAsync<string>("SELECT cost_center FROM payments WHERE payment_id = @id", new { id = id.ToString() }));
        Assert.Equal(1500m, await AmountInTableAsync(id));
        Assert.Empty(await db.RunAsync<GetDeletedPaymentsHandler, IReadOnlyList<DeletedPaymentResponse>>(h => h.HandleAsync(_customerId, Ct)));
        Assert.Equal([ChangeType.Registered, ChangeType.Deleted, ChangeType.Restored], (await HistoryAsync(id)).Select(e => e.ChangeType));
    }

    [Fact]
    public async Task Legacy_update_is_recorded_by_reconciliation()
    {
        var id = await RegisterAsync(1500m);
        await db.LegacySqlAsync("UPDATE payments SET amount = 1499.90, method = 'BankSlip' WHERE payment_id = @id", new { id = id.ToString() });

        await ReconcileAsync();

        var outside = (await HistoryAsync(id))[^1];
        Assert.Equal(EventSources.Legacy, outside.Source);
        Assert.Equal("legacy-system", outside.PerformedBy);
        Assert.Contains(new FieldChange("amount", 1500m, 1499.90m), outside.Changes);
        Assert.Contains(new FieldChange("method", PaymentMethod.Pix, PaymentMethod.BankSlip), outside.Changes);

        // Rodar de novo não duplica: a impressão digital já foi atualizada.
        await ReconcileAsync();
        Assert.Equal(2, (await HistoryAsync(id)).Length);
    }

    [Fact]
    public async Task Legacy_delete_and_insert_are_recorded_by_reconciliation()
    {
        var deletedByLegacy = await RegisterAsync();
        var insertedByLegacy = Guid.NewGuid();
        await db.LegacySqlAsync("DELETE FROM payments WHERE payment_id = @id", new { id = deletedByLegacy.ToString() });
        await db.LegacySqlAsync("""
            INSERT INTO payments (payment_id, customer_id, amount, currency, payment_date, method, description, cost_center)
            VALUES (@id, @customer, 77.70, 'BRL', '2026-11-20', 'Cash', 'Lançado pelo legado', 'CC-1')
            """, new { id = insertedByLegacy.ToString(), customer = _customerId.ToString() });

        await ReconcileAsync();

        var deletion = (await HistoryAsync(deletedByLegacy))[^1];
        Assert.Equal(ChangeType.Deleted, deletion.ChangeType);
        Assert.Equal(EventSources.Legacy, deletion.Source);

        var insertion = Assert.Single(await HistoryAsync(insertedByLegacy));
        Assert.Equal(ChangeType.Registered, insertion.ChangeType);
        Assert.Equal(EventSources.Legacy, insertion.Source);

        // O excluído pelo legado pode ser restaurado pela API: a linha volta igual.
        await RestoreAsync(deletedByLegacy);
        Assert.Equal(1500m, await AmountInTableAsync(deletedByLegacy));
    }

    [Fact]
    public async Task Command_after_legacy_change_records_it_first_and_rejects_the_stale_version()
    {
        var id = await RegisterAsync(1500m);
        await db.LegacySqlAsync("UPDATE payments SET amount = 1600 WHERE payment_id = @id", new { id = id.ToString() });

        // Usuário estava vendo a v1: recebe conflito em vez de sobrescrever o legado sem registro.
        await Assert.ThrowsAsync<ConcurrencyException>(() => AmendAsync(id, 1700m, expectedVersion: 1));

        var history = await HistoryAsync(id);
        Assert.Equal(EventSources.Legacy, history[^1].Source);      // a mudança do legado já está no histórico
        Assert.Equal(1600m, await AmountInTableAsync(id));          // nada foi sobrescrito

        // Recarregou (v2): agora a alteração passa.
        await AmendAsync(id, 1700m, expectedVersion: 2);
        Assert.Equal(1700m, await AmountInTableAsync(id));
    }

    [Fact]
    public async Task Stale_version_does_not_touch_the_table()
    {
        var id = await RegisterAsync(1500m);
        await AmendAsync(id, 1501m, expectedVersion: 1);

        await Assert.ThrowsAsync<ConcurrencyException>(() => AmendAsync(id, 9999m, expectedVersion: 1));

        Assert.Equal(1501m, await AmountInTableAsync(id));          // a tabela não recebeu o 9999
        Assert.Equal(2, (await HistoryAsync(id)).Length);
    }

    [Fact]
    public async Task Baseline_import_brings_existing_rows_into_the_history()
    {
        var seeded = Guid.Parse("0b7e3c10-0000-4000-8000-000000000001"); // do script da tabela legada
        var entry = Assert.Single(await HistoryAsync(seeded));
        Assert.Equal(ChangeType.Imported, entry.ChangeType);
        Assert.Equal(EventSources.Import, entry.Source);

        var again = await db.RunAsync<IEnumerable<IExternalChangeCapture>, CaptureResult>(c => c.First(x => x.StreamType == "payment").ImportBaselineAsync(Ct));
        Assert.Equal(0, again.Recorded);
    }
}
