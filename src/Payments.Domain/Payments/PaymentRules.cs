using Payments.Domain.Abstractions;

namespace Payments.Domain.Payments;

/// <summary>
/// Regras de negócio do pagamento. No modo Histórico de eventos elas continuam no sistema (não na biblioteca):
/// a biblioteca só registra o que aconteceu.
/// </summary>
public static class PaymentRules
{
    public static void EnsureCustomer(Guid customerId)
    {
        if (customerId == Guid.Empty)
            throw new DomainException("O identificador do cliente é obrigatório.");
    }

    public static void EnsureChanged(PaymentDetails current, PaymentDetails requested)
    {
        if (current == requested)
            throw new DomainException("Nenhuma alteração foi informada: os dados são iguais aos atuais.");
    }

    public static string RequireDeletionReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? throw new DomainException("Informe o motivo da exclusão.") : reason.Trim();

    public static string? NormalizeReason(string? reason) => string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
}
