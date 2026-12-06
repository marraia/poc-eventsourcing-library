using Marraia.EventSourcing.Aggregates;
using Marraia.EventSourcing.Events;
using Marraia.EventSourcing.History;
using Payments.Application.Abstractions;
using Payments.Application.Payments.History;
using Payments.Domain.Orders;

namespace Payments.Application.Orders;

public sealed record PlaceOrderCommand(Guid CustomerId, string Description);
public sealed record AddOrderItemCommand(Guid OrderId, long? ExpectedVersion, string Sku, int Quantity, decimal UnitPrice);
public sealed record RemoveOrderItemCommand(Guid OrderId, long? ExpectedVersion, string Sku, string? Reason);
public sealed record OrderActionCommand(Guid OrderId, long? ExpectedVersion, string? Reason);
public sealed record OrderCommandResult(Guid OrderId, int Version);

/// <summary>
/// Comandos do pedido no modo <b>Event Sourcing puro</b>. Compare com <c>InvoiceCommands</c> (Histórico de eventos):
/// aqui não há tabela para gravar nem <c>RecordAsync</c>. O caso de uso só carrega o agregado, chama o método do
/// domínio e o repositório grava os eventos (e atualiza a projeção orders_read) numa transação.
/// </summary>
public sealed class OrderCommands(IAggregateRepository<Order, Guid> orders)
{
    public async Task<OrderCommandResult> PlaceAsync(PlaceOrderCommand command, CancellationToken ct)
    {
        var order = Order.Place(Guid.CreateVersion7(), command.CustomerId, command.Description);
        var version = await orders.CreateAsync(order, ct);
        return new OrderCommandResult(order.Id, (int)version);
    }

    public Task<OrderCommandResult> AddItemAsync(AddOrderItemCommand c, CancellationToken ct) =>
        Run(c.OrderId, c.ExpectedVersion, o => o.AddItem(c.Sku, c.Quantity, c.UnitPrice), ct);

    public Task<OrderCommandResult> RemoveItemAsync(RemoveOrderItemCommand c, CancellationToken ct) =>
        Run(c.OrderId, c.ExpectedVersion, o => o.RemoveItem(c.Sku, c.Reason), ct);

    public Task<OrderCommandResult> ShipAsync(OrderActionCommand c, CancellationToken ct) => Run(c.OrderId, c.ExpectedVersion, o => o.Ship(), ct);

    public Task<OrderCommandResult> CancelAsync(OrderActionCommand c, CancellationToken ct) => Run(c.OrderId, c.ExpectedVersion, o => o.Cancel(c.Reason), ct);

    /// <summary>Exclusão: só um evento. O pedido continua inteiro no event store e some da projeção.</summary>
    public Task<OrderCommandResult> DeleteAsync(OrderActionCommand c, CancellationToken ct) => Run(c.OrderId, c.ExpectedVersion, o => o.Delete(c.Reason), ct);

    /// <summary>Restauração: outro evento. Não há linha para recriar; o estado volta reaplicando os eventos.</summary>
    public Task<OrderCommandResult> RestoreAsync(OrderActionCommand c, CancellationToken ct) => Run(c.OrderId, c.ExpectedVersion, o => o.Restore(c.Reason), ct);

    /// <summary>Carrega, executa o comando e grava, com a versão esperada (409 se outro usuário gravou antes).</summary>
    private async Task<OrderCommandResult> Run(Guid orderId, long? expectedVersion, Action<Order> command, CancellationToken ct) =>
        new(orderId, (int)await orders.UpdateAsync(orderId, command, expectedVersion, ct));
}

// ---------------------------------------------------------------- consultas

public sealed record OrderLineResponse(string Sku, int Quantity, decimal UnitPrice, decimal Total);

public sealed record OrderResponse(
    Guid OrderId, Guid CustomerId, string Description, OrderStatus Status, int ItemCount, decimal Total, int Version, bool IsDeleted,
    IReadOnlyList<OrderLineResponse>? Lines = null);

public sealed record OrderHistoryEntry(
    int Version, ChangeType ChangeType, string Source, DateTimeOffset OccurredAt, string PerformedBy, string? Reason, string EventType,
    IReadOnlyList<FieldChange> Changes, string Data);

public sealed record OrderHistoryResponse(Guid OrderId, OrderResponse Current, IReadOnlyList<OrderHistoryEntry> Entries);

/// <summary>Leitura da projeção orders_read (a lista por cliente).</summary>
public interface IOrdersReadModel
{
    Task<IReadOnlyList<OrderResponse>> ListByCustomerAsync(Guid customerId, CancellationToken ct);
}

/// <summary>
/// Consultas do pedido: a lista vem da projeção (tabela orders_read); o pedido em si vem dos eventos (repositório);
/// o histórico e os excluídos vêm do mesmo <c>IEventHistory</c> usado por pagamentos e faturas.
/// </summary>
public sealed class OrderQueries(
    IOrdersReadModel readModel,
    IAggregateRepository<Order, Guid> orders,
    IEventHistory<OrderState, Guid> histories,
    IProjectionRebuilder<Order> rebuilder)
{
    public async Task<IReadOnlyList<OrderResponse>> ListAsync(Guid customerId, bool includeDeleted, CancellationToken ct)
    {
        var active = await readModel.ListByCustomerAsync(customerId, ct);
        if (!includeDeleted) return active;
        var deleted = await histories.GetDeletedAsync(customerId.ToString(), ct);
        return active.Concat(deleted.Select(h => From(h.Current.State!, h.Current.Version, isDeleted: true))).ToList();
    }

    /// <summary>O pedido reconstruído dos eventos; <paramref name="version"/> = como estava naquela versão.</summary>
    public async Task<OrderResponse> GetAsync(Guid orderId, long? version, CancellationToken ct)
    {
        var order = version is { } v
            ? await orders.FindAtVersionAsync(orderId, v, ct)
            : await orders.FindAsync(orderId, ct);
        return order is null
            ? throw new NotFoundException(version is null ? $"Pedido {orderId} não encontrado." : $"Pedido {orderId} não tem a versão {version}.")
            : From(order);
    }

    public async Task<OrderHistoryResponse> HistoryAsync(Guid orderId, CancellationToken ct)
    {
        var history = await histories.GetAsync(orderId, ct) ?? throw new NotFoundException($"Pedido {orderId} não encontrado.");
        var current = await GetAsync(orderId, null, ct);
        var entries = history.Entries.Zip(history.Events, (e, raw) => new OrderHistoryEntry(
                (int)e.Version, ToChangeType(e.Kind), e.Source, e.OccurredAt, e.PerformedBy, e.Reason, e.EventType, e.Changes, raw.RawData))
            .ToList();
        return new OrderHistoryResponse(orderId, current, entries);
    }

    /// <summary>Apaga nada: reescreve orders_read a partir dos eventos (projeção nova, corrigida ou perdida).</summary>
    public Task<int> RebuildProjectionAsync(CancellationToken ct) => rebuilder.RebuildAsync(ct);

    private static OrderResponse From(Order o) => new(o.Id, o.CustomerId, o.Description, o.Status, o.Lines.Sum(l => l.Quantity), o.Total,
        (int)o.Version, o.IsDeleted, o.Lines.Select(l => new OrderLineResponse(l.Sku, l.Quantity, l.UnitPrice, l.Total)).ToList());

    private static OrderResponse From(OrderState s, long version, bool isDeleted) =>
        new(s.OrderId, s.CustomerId, s.Description, s.Status, s.ItemCount, s.Total, (int)version, isDeleted);

    private static ChangeType ToChangeType(ChangeKind kind) => kind switch
    {
        ChangeKind.Created => ChangeType.Registered,
        ChangeKind.Deleted => ChangeType.Deleted,
        ChangeKind.Restored => ChangeType.Restored,
        ChangeKind.Imported => ChangeType.Imported,
        _ => ChangeType.Amended,
    };
}
