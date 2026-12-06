using Dapper;
using Marraia.EventSourcing;
using Marraia.EventSourcing.Relational.Aggregates;
using Marraia.MySql.Repositories.Interfaces;
using Payments.Application.Orders;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Orders;

/// <summary>
/// Projeção inline do pedido: mantém a tabela orders_read para a lista por cliente. Roda na MESMA transação dos
/// eventos (se ela falhar, os eventos também não são gravados) e grava a partir do estado do agregado, então é
/// idempotente: a reconstrução (IProjectionRebuilder) chama de novo e o resultado é o mesmo.
/// </summary>
internal sealed class OrdersReadProjection(TimeProvider time) : IRelationalInlineProjection<Order>
{
    public Task ApplyAsync(RelationalProjectionContext context, Order order, IReadOnlyList<StoredEvent> events, CancellationToken cancellationToken)
    {
        // Pedido excluído: some da lista (os eventos continuam no event store; "excluídos" vem do histórico).
        if (order.IsDeleted)
            return context.Connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM orders_read WHERE order_id = @id", new { id = context.StreamId }, context.Transaction, cancellationToken: cancellationToken));

        var state = order.ToState();
        return context.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO orders_read (order_id, customer_id, description, status, item_count, total, version, updated_at)
            VALUES (@id, @customerId, @description, @status, @itemCount, @total, @version, @at)
            ON DUPLICATE KEY UPDATE description = VALUES(description), status = VALUES(status), item_count = VALUES(item_count),
                                    total = VALUES(total), version = VALUES(version), updated_at = VALUES(updated_at)
            """,
            new
            {
                id = context.StreamId, customerId = state.CustomerId.ToString(), state.Description, status = state.Status.ToString(),
                state.ItemCount, state.Total, version = events[^1].Version, at = time.GetUtcNow().UtcDateTime,
            },
            context.Transaction, cancellationToken: cancellationToken));
    }
}

/// <summary>Leitura da projeção (Dapper + Marraia.MySql, como as outras consultas).</summary>
internal sealed class OrdersReadModel(IDbConnectionFactory connections) : IOrdersReadModel
{
    public async Task<IReadOnlyList<OrderResponse>> ListByCustomerAsync(Guid customerId, CancellationToken ct)
    {
        using var c = connections.CreateConnection();
        c.Open();
        var rows = await c.QueryAsync<Row>(new CommandDefinition("""
            SELECT order_id AS OrderId, customer_id AS CustomerId, description AS Description, status AS Status,
                   item_count AS ItemCount, total AS Total, version AS Version
            FROM orders_read WHERE customer_id = @id ORDER BY updated_at DESC
            """, new { id = customerId.ToString() }, cancellationToken: ct));
        return rows.Select(r => new OrderResponse(r.OrderId, r.CustomerId, r.Description,
            Enum.Parse<OrderStatus>(r.Status), r.ItemCount, r.Total, (int)r.Version, IsDeleted: false)).ToList();
    }

    // CHAR(36) chega como Guid pelo driver MySql.Data (o mesmo de Marraia.MySql).
    private sealed record Row(Guid OrderId, Guid CustomerId, string Description, string Status, int ItemCount, decimal Total, long Version);
}
