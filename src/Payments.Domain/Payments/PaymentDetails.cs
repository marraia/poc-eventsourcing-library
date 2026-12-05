using Payments.Domain.Abstractions;

namespace Payments.Domain.Payments;

/// <summary>
/// Dados editáveis de um pagamento. Value object: igualdade por valor,
/// o que permite detectar alterações "vazias" (sem mudança real).
/// </summary>
public sealed record PaymentDetails
{
    public const int DescriptionMaxLength = 250;

    public decimal Amount { get; }
    public string Currency { get; }
    public DateOnly PaymentDate { get; }
    public PaymentMethod Method { get; }
    public string? Description { get; }

    private PaymentDetails(decimal amount, string currency, DateOnly paymentDate, PaymentMethod method, string? description)
    {
        Amount = amount;
        Currency = currency;
        PaymentDate = paymentDate;
        Method = method;
        Description = description;
    }

    /// <summary>Cria dados novos, aplicando as regras de validação atuais.</summary>
    public static PaymentDetails Create(decimal amount, string currency, DateOnly paymentDate, PaymentMethod method, string? description)
    {
        if (amount <= 0)
            throw new DomainException("O valor do pagamento deve ser maior que zero.");

        if (decimal.Round(amount, 2) != amount)
            throw new DomainException("O valor do pagamento deve ter no máximo 2 casas decimais.");

        var normalizedCurrency = currency?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedCurrency.Length != 3 || !normalizedCurrency.All(char.IsAsciiLetterUpper))
            throw new DomainException("A moeda deve ser um código ISO 4217 de 3 letras (ex.: BRL).");

        if (!Enum.IsDefined(method))
            throw new DomainException("Método de pagamento inválido.");

        var normalizedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (normalizedDescription?.Length > DescriptionMaxLength)
            throw new DomainException($"A descrição deve ter no máximo {DescriptionMaxLength} caracteres.");

        return new PaymentDetails(amount, normalizedCurrency, paymentDate, method, normalizedDescription);
    }

    /// <summary>
    /// Reconstrói a partir de dados já gravados (tabela ou histórico), SEM revalidar: são fatos do passado.
    /// Se as regras de validação mudarem, dados antigos continuam sendo carregados.
    /// </summary>
    public static PaymentDetails FromStored(decimal amount, string currency, DateOnly paymentDate, PaymentMethod method, string? description)
        => new(amount, currency, paymentDate, method, description);
}
