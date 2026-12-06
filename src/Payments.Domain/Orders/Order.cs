using Marraia.EventSourcing.Aggregates;
using Marraia.EventSourcing.Events;
using Payments.Domain.Abstractions;

namespace Payments.Domain.Orders;

public enum OrderStatus { Open, Shipped, Cancelled }

/// <summary>Uma linha do pedido.</summary>
public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice)
{
    public decimal Total => Quantity * UnitPrice;
}

/// <summary>
/// O estado do pedido como aparece no histórico, na comparação entre versões e na auditoria.
/// <c>Items</c> é um resumo em texto ("A x2, B x1") para o diff mostrar a mudança dos itens.
/// </summary>
public sealed record OrderState(Guid OrderId, Guid CustomerId, string Description, OrderStatus Status, int ItemCount, decimal Total, string Items);

/// <summary>
/// Agregado do modo Event Sourcing puro. As regras ficam aqui: os comandos validam e chamam <c>Raise</c>; o
/// <see cref="When"/> só aplica o fato (roda de novo a cada leitura, reaplicando todos os eventos do pedido).
/// </summary>
public sealed class Order : AggregateRoot<Guid>, IHasState<OrderState>
{
    private readonly List<OrderLine> _lines = [];

    private Order() { }   // a biblioteca usa para reconstruir o pedido a partir dos eventos

    public Guid CustomerId { get; private set; }
    public string Description { get; private set; } = "";
    public OrderStatus Status { get; private set; }
    public IReadOnlyList<OrderLine> Lines => _lines;
    public decimal Total => _lines.Sum(l => l.Total);

    // ------------------------------------------------------------ comandos (decidem)

    public static Order Place(Guid orderId, Guid customerId, string description)
    {
        if (string.IsNullOrWhiteSpace(description)) throw new DomainException("Informe a descrição do pedido.");
        var order = new Order();
        order.Raise(new OrderPlaced(orderId, customerId, description.Trim()));
        return order;
    }

    public void AddItem(string sku, int quantity, decimal unitPrice)
    {
        EnsureOpen("receber itens");
        if (string.IsNullOrWhiteSpace(sku)) throw new DomainException("Informe o SKU.");
        if (quantity <= 0) throw new DomainException("A quantidade precisa ser maior que zero.");
        if (unitPrice <= 0) throw new DomainException("O preço precisa ser maior que zero.");
        Raise(new OrderItemAdded(sku.Trim().ToUpperInvariant(), quantity, decimal.Round(unitPrice, 2)));
    }

    public void RemoveItem(string sku, string? reason)
    {
        EnsureOpen("ter itens removidos");
        var normalized = sku.Trim().ToUpperInvariant();
        if (_lines.All(l => l.Sku != normalized)) throw new DomainException($"O pedido não tem o item {normalized}.");
        Raise(new OrderItemRemoved(normalized, Reason(reason)));
    }

    public void Ship()
    {
        EnsureOpen("ser enviados");
        if (_lines.Count == 0) throw new DomainException("Pedido sem itens não pode ser enviado.");
        Raise(new OrderShipped());
    }

    public void Cancel(string? reason)
    {
        EnsureOpen("ser cancelados");
        Raise(new OrderCancelled(Reason(reason) ?? throw new DomainException("Informe o motivo para cancelar.")));
    }

    public void Delete(string? reason)
    {
        if (Status == OrderStatus.Shipped) throw new DomainException("Pedido enviado não pode ser excluído.");
        Raise(new OrderDeleted(Reason(reason) ?? throw new DomainException("Informe o motivo para excluir.")));
    }

    public void Restore(string? reason)
    {
        if (!IsDeleted) throw new DomainException("Somente pedidos excluídos podem ser restaurados.");
        Raise(new OrderRestored(Reason(reason)));
    }

    // ------------------------------------------------------------ When (só aplica)

    protected override void When(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case OrderPlaced e:
                Id = e.OrderId; CustomerId = e.CustomerId; Description = e.Description; Status = OrderStatus.Open;
                break;
            case OrderItemAdded e:
                var existing = _lines.FindIndex(l => l.Sku == e.Sku);
                if (existing >= 0) _lines[existing] = _lines[existing] with { Quantity = _lines[existing].Quantity + e.Quantity, UnitPrice = e.UnitPrice };
                else _lines.Add(new OrderLine(e.Sku, e.Quantity, e.UnitPrice));
                break;
            case OrderItemRemoved e:
                _lines.RemoveAll(l => l.Sku == e.Sku);
                break;
            case OrderShipped:
                Status = OrderStatus.Shipped;
                break;
            case OrderCancelled:
                Status = OrderStatus.Cancelled;
                break;
            // OrderDeleted / OrderRestored: a base controla IsDeleted pelo Kind do evento; o estado não muda.
        }
    }

    public OrderState ToState() => new(Id, CustomerId, Description, Status, _lines.Sum(l => l.Quantity), Total,
        string.Join(", ", _lines.Select(l => $"{l.Sku} x{l.Quantity}")));

    private void EnsureOpen(string what)
    {
        if (Status != OrderStatus.Open) throw new DomainException($"Somente pedidos em aberto podem {what}.");
    }

    private static string? Reason(string? reason) => string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
}
