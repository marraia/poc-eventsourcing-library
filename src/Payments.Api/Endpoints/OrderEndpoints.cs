using Payments.Application.Orders;

namespace Payments.Api.Endpoints;

public sealed record PlaceOrderRequest(string Description);
public sealed record AddOrderItemRequest(string Sku, int Quantity, decimal UnitPrice, long? ExpectedVersion);
public sealed record RemoveOrderItemRequest(string Sku, string? Reason, long? ExpectedVersion);
public sealed record OrderActionRequest(string? Reason, long? ExpectedVersion);

/// <summary>Pedidos: modo Event Sourcing puro (o estado vem dos eventos; orders_read é só uma projeção).</summary>
public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var customer = app.MapGroup("/customers/{customerId:guid}/orders").WithTags("Pedidos (Event Sourcing)");
        customer.MapGet("", async (Guid customerId, bool? includeDeleted, OrderQueries q, CancellationToken ct) =>
                Results.Ok(await q.ListAsync(customerId, includeDeleted ?? true, ct)))
            .WithSummary("Pedidos do cliente: ativos da projeção orders_read, excluídos do event store");
        customer.MapPost("", async (Guid customerId, PlaceOrderRequest body, OrderCommands c, CancellationToken ct) =>
            {
                var result = await c.PlaceAsync(new PlaceOrderCommand(customerId, body.Description), ct);
                return Results.Created($"/orders/{result.OrderId}", result);
            })
            .WithSummary("Cria um pedido (evento order-placed)");

        var order = app.MapGroup("/orders/{orderId:guid}").WithTags("Pedidos (Event Sourcing)");
        order.MapGet("", async (Guid orderId, long? version, OrderQueries q, CancellationToken ct) =>
                Results.Ok(await q.GetAsync(orderId, version, ct)))
            .WithSummary("O pedido reconstruído dos eventos (?version=N: como estava naquela versão)");
        order.MapGet("/history", async (Guid orderId, OrderQueries q, CancellationToken ct) =>
                Results.Ok(await q.HistoryAsync(orderId, ct)))
            .WithSummary("Histórico do pedido, com o diff de cada versão e o evento gravado");
        order.MapPost("/items", async (Guid orderId, AddOrderItemRequest b, OrderCommands c, CancellationToken ct) =>
                Results.Ok(await c.AddItemAsync(new AddOrderItemCommand(orderId, b.ExpectedVersion, b.Sku, b.Quantity, b.UnitPrice), ct)))
            .WithSummary("Adiciona um item");
        order.MapPost("/items/remove", async (Guid orderId, RemoveOrderItemRequest b, OrderCommands c, CancellationToken ct) =>
                Results.Ok(await c.RemoveItemAsync(new RemoveOrderItemCommand(orderId, b.ExpectedVersion, b.Sku, b.Reason), ct)))
            .WithSummary("Remove um item");
        order.MapPost("/ship", (Guid orderId, OrderActionRequest b, OrderCommands c, CancellationToken ct) => Run(c.ShipAsync, orderId, b, ct))
            .WithSummary("Envia o pedido");
        order.MapPost("/cancel", (Guid orderId, OrderActionRequest b, OrderCommands c, CancellationToken ct) => Run(c.CancelAsync, orderId, b, ct))
            .WithSummary("Cancela (motivo obrigatório)");
        order.MapPost("/delete", (Guid orderId, OrderActionRequest b, OrderCommands c, CancellationToken ct) => Run(c.DeleteAsync, orderId, b, ct))
            .WithSummary("Exclui: um evento; nada sai do event store");
        order.MapPost("/restore", (Guid orderId, OrderActionRequest b, OrderCommands c, CancellationToken ct) => Run(c.RestoreAsync, orderId, b, ct))
            .WithSummary("Restaura: outro evento");

        app.MapPost("/admin/projections/orders/rebuild", async (OrderQueries q, CancellationToken ct) =>
                Results.Ok(new { rebuilt = await q.RebuildProjectionAsync(ct) }))
            .WithTags("Pedidos (Event Sourcing)")
            .WithSummary("Reescreve a projeção orders_read a partir dos eventos");
        return app;
    }

    private static async Task<IResult> Run(Func<OrderActionCommand, CancellationToken, Task<OrderCommandResult>> action,
        Guid orderId, OrderActionRequest body, CancellationToken ct) =>
        Results.Ok(await action(new OrderActionCommand(orderId, body.ExpectedVersion, body.Reason), ct));
}
