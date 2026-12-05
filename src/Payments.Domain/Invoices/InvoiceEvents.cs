using Marraia.EventSourcing.Events;

namespace Payments.Domain.Invoices;

// Eventos da fatura: segunda tabela no mesmo event store (stream type "invoice").
// Mesmas regras dos eventos de pagamento: nome estável, Kind para o histórico, só a intenção no evento
// (o estado depois da mudança é lido da tabela invoices pela biblioteca, na mesma transação).

[EventType("invoice-issued", Kind = ChangeKind.Created)]
public sealed record InvoiceIssued : IDomainEvent;

[EventType("invoice-amended", Kind = ChangeKind.Amended)]
public sealed record InvoiceAmended(string? Reason) : IDomainEvent, IHasReason;

[EventType("invoice-paid", Kind = ChangeKind.Amended)]
public sealed record InvoicePaid : IDomainEvent;

[EventType("invoice-cancelled", Kind = ChangeKind.Amended)]
public sealed record InvoiceCancelled(string Reason) : IDomainEvent, IHasReason;

[EventType("invoice-deleted", Kind = ChangeKind.Deleted)]
public sealed record InvoiceDeleted(string Reason) : IDomainEvent, IHasReason;

[EventType("invoice-restored", Kind = ChangeKind.Restored)]
public sealed record InvoiceRestored(string? Reason) : IDomainEvent, IHasReason;
