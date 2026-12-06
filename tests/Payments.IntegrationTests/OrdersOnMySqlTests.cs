using Marraia.EventSourcing;
using Marraia.EventSourcing.Metadata;
using Payments.Application.Orders;
using Payments.Application.Payments.History;
using Payments.Domain.Abstractions;
using Payments.Domain.Orders;

namespace Payments.IntegrationTests;

/// <summary>
/// Pedidos no modo Event Sourcing puro: não há tabela de estado. O pedido vem dos eventos; orders_read é uma projeção
/// atualizada na mesma transação e reconstruível.
/// </summary>
[Collection(nameof(MySqlCollection))]
public sealed class OrdersOnMySqlTests(MySqlFixture db)
{
    private readonly Guid _customerId = Guid.NewGuid();
    private static readonly CancellationToken Ct = CancellationToken.None;

    private Task<T> Commands<T>(Func<OrderCommands, Task<T>> action) => db.RunAsync(action);
    private Task<T> Queries<T>(Func<OrderQueries, Task<T>> action) => db.RunAsync(action);

    private async Task<Guid> PlaceAsync()
    {
        using var _ = EventContextScope.Begin("maria");
        return (await Commands(c => c.PlaceAsync(new PlaceOrderCommand(_customerId, "Material de escritório"), Ct))).OrderId;
    }

    [Fact]
    public async Task State_comes_from_the_events_and_the_projection_follows_in_the_same_transaction()
    {
        var id = await PlaceAsync();
        using (EventContextScope.Begin("joao"))
        {
            await Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, 1, "caneta", 10, 2.50m), Ct));
            await Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, 2, "papel", 2, 30m), Ct));
            await Commands(c => c.RemoveItemAsync(new RemoveOrderItemCommand(id, 3, "PAPEL", "sem estoque"), Ct));
            await Commands(c => c.ShipAsync(new OrderActionCommand(id, 4, null), Ct));
        }

        var order = await Queries(q => q.GetAsync(id, null, Ct));
        Assert.Equal((OrderStatus.Shipped, 25.00m, 5), (order.Status, order.Total, order.Version));
        Assert.Equal("CANETA", Assert.Single(order.Lines!).Sku);

        // viagem no tempo: reaplica os eventos até a versão pedida
        Assert.Equal(85.00m, (await Queries(q => q.GetAsync(id, 3, Ct))).Total);

        var history = await Queries(q => q.HistoryAsync(id, Ct));
        Assert.Equal(["order-placed", "order-item-added", "order-item-added", "order-item-removed", "order-shipped"],
            history.Entries.Select(e => e.EventType));
        Assert.Equal("sem estoque", history.Entries[3].Reason);
        Assert.Contains(history.Entries[3].Changes, c => c.Field == "items" && $"{c.From}" == "CANETA x10, PAPEL x2" && $"{c.To}" == "CANETA x10");

        // projeção atualizada na mesma transação; nenhuma tabela "orders" com o estado
        Assert.Equal("Shipped", await db.ScalarAsync<string>("SELECT status FROM orders_read WHERE order_id = @id", new { id = id.ToString() }));
        Assert.Equal(5L, await db.ScalarAsync<long>("SELECT version FROM orders_read WHERE order_id = @id", new { id = id.ToString() }));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'orders'"));
    }

    [Fact]
    public async Task Rules_live_in_the_aggregate_and_a_stale_version_gets_a_conflict()
    {
        var id = await PlaceAsync();
        await Assert.ThrowsAsync<DomainException>(() => Commands(c => c.ShipAsync(new OrderActionCommand(id, null, null), Ct)));   // sem itens
        await Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, 1, "A", 1, 1m), Ct));
        await Assert.ThrowsAsync<ConcurrencyException>(() => Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, 1, "B", 1, 1m), Ct)));
        Assert.Equal(2, (await Queries(q => q.GetAsync(id, null, Ct))).Version);
    }

    [Fact]
    public async Task Delete_is_an_event_and_restore_brings_back_the_same_state()
    {
        var id = await PlaceAsync();
        await Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, null, "A", 3, 5m), Ct));
        await Commands(c => c.DeleteAsync(new OrderActionCommand(id, null, "pedido duplicado"), Ct));

        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM orders_read WHERE order_id = @id", new { id = id.ToString() }));
        var listed = await Queries(q => q.ListAsync(_customerId, true, Ct));
        Assert.True(listed.Single(o => o.OrderId == id).IsDeleted);
        await Assert.ThrowsAsync<StreamNotFoundException>(() => Commands(c => c.ShipAsync(new OrderActionCommand(id, null, null), Ct)));

        await Commands(c => c.RestoreAsync(new OrderActionCommand(id, null, "engano"), Ct));
        var order = await Queries(q => q.GetAsync(id, null, Ct));
        Assert.Equal((15m, false), (order.Total, order.IsDeleted));
        Assert.Equal([ChangeType.Registered, ChangeType.Amended, ChangeType.Deleted, ChangeType.Restored],
            (await Queries(q => q.HistoryAsync(id, Ct))).Entries.Select(e => e.ChangeType));
    }

    [Fact]
    public async Task Projection_can_be_rebuilt_from_the_events()
    {
        var id = await PlaceAsync();
        await Commands(c => c.AddItemAsync(new AddOrderItemCommand(id, null, "A", 2, 7m), Ct));
        await db.LegacySqlAsync("DELETE FROM orders_read WHERE order_id = @id", new { id = id.ToString() });

        Assert.True(await Queries(q => q.RebuildProjectionAsync(Ct)) >= 1);
        Assert.Equal(14.00m, await db.ScalarAsync<decimal>("SELECT total FROM orders_read WHERE order_id = @id", new { id = id.ToString() }));
    }
}
