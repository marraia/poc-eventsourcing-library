using Payments.Domain.Payments;

namespace Payments.Application.Payments;

/// <summary>
/// Uma linha da tabela payments, nas colunas que importam para o histórico. É também o <c>TState</c> da
/// Marraia.EventSourcing: cada evento guarda esse estado, e o histórico compara versões campo a campo.
/// </summary>
/// <remarks>A coluna cost_center não está aqui de propósito: não entra no histórico, mas é preservada na restauração.</remarks>
public sealed record PaymentState(
    Guid PaymentId,
    Guid CustomerId,
    decimal Amount,
    string Currency,
    DateOnly PaymentDate,
    PaymentMethod Method,
    string? Description)
{
    public PaymentDetails Details => PaymentDetails.FromStored(Amount, Currency, PaymentDate, Method, Description);
}
