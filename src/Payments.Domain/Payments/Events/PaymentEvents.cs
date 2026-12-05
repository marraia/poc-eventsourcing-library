using Marraia.EventSourcing.Events;

namespace Payments.Domain.Payments.Events;

// Eventos de domínio do pagamento, gravados pela Marraia.EventSourcing no modo Histórico de eventos.
//
// - O nome em [EventType] é o que fica gravado no banco: estável, nunca muda.
// - Kind diz como o evento aparece no histórico e na auditoria.
// - Os eventos NÃO repetem os dados do pagamento: a biblioteca lê a linha da tabela payments na mesma
//   transação e guarda o estado depois da mudança. O evento carrega só a intenção (o que aconteceu e por quê).
// - Mudanças feitas direto no banco (legado) e a carga inicial usam eventos internos da biblioteca
//   (es-row-changed-externally, es-row-imported...), com origem "legacy" ou "import".

[EventType("payment-registered", Kind = ChangeKind.Created)]
public sealed record PaymentRegistered : IDomainEvent;

[EventType("payment-amended", Kind = ChangeKind.Amended)]
public sealed record PaymentAmended(string? Reason) : IDomainEvent, IHasReason;

[EventType("payment-deleted", Kind = ChangeKind.Deleted)]
public sealed record PaymentDeleted(string Reason) : IDomainEvent, IHasReason;

[EventType("payment-restored", Kind = ChangeKind.Restored)]
public sealed record PaymentRestored(string? Reason) : IDomainEvent, IHasReason;
