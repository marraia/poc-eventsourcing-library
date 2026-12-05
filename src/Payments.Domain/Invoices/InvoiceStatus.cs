using Payments.Domain.Abstractions;

namespace Payments.Domain.Invoices;

public enum InvoiceStatus { Open, Paid, Cancelled }

/// <summary>Regras da fatura (o sistema continua dono delas; a biblioteca só registra o histórico).</summary>
public static class InvoiceRules
{
    public static decimal ValidTotal(decimal total) =>
        total > 0 ? decimal.Round(total, 2) : throw new DomainException("O total da fatura precisa ser maior que zero.");

    public static void EnsureOpen(InvoiceStatus status, string action)
    {
        if (status != InvoiceStatus.Open)
            throw new DomainException($"Só faturas em aberto podem ser {action} (situação atual: {status}).");
    }

    public static string RequireReason(string? reason, string action) =>
        string.IsNullOrWhiteSpace(reason) ? throw new DomainException($"Informe o motivo para {action} a fatura.") : reason.Trim();
}
