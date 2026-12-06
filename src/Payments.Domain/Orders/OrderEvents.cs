using Marraia.EventSourcing.Events;

namespace Payments.Domain.Orders;

// Eventos do pedido (modo Event Sourcing puro). São a ÚNICA fonte da verdade: não existe tabela com o estado.
// Por isso carregam todos os dados do fato (o item, o preço), não só a intenção.

[EventType("order-placed", Kind = ChangeKind.Created)]
public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, string Description) : IDomainEvent;

[EventType("order-item-added", Kind = ChangeKind.Amended)]
public sealed record OrderItemAdded(string Sku, int Quantity, decimal UnitPrice) : IDomainEvent;

[EventType("order-item-removed", Kind = ChangeKind.Amended)]
public sealed record OrderItemRemoved(string Sku, string? Reason) : IDomainEvent, IHasReason;

[EventType("order-shipped", Kind = ChangeKind.Amended)]
public sealed record OrderShipped : IDomainEvent;

[EventType("order-cancelled", Kind = ChangeKind.Amended)]
public sealed record OrderCancelled(string Reason) : IDomainEvent, IHasReason;

/// <summary>Exclusão em Event Sourcing: um evento. Nada é apagado do banco.</summary>
[EventType("order-deleted", Kind = ChangeKind.Deleted)]
public sealed record OrderDeleted(string Reason) : IDomainEvent, IHasReason;

[EventType("order-restored", Kind = ChangeKind.Restored)]
public sealed record OrderRestored(string? Reason) : IDomainEvent, IHasReason;
