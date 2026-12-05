using Payments.Domain.Abstractions;
using Payments.Domain.Payments;

namespace Payments.Tests;

/// <summary>As regras de negócio continuam no sistema; a biblioteca só registra o histórico.</summary>
public sealed class PaymentRulesTests
{
    private static PaymentDetails Details(decimal amount = 10m) =>
        PaymentDetails.Create(amount, "brl", new DateOnly(2026, 11, 5), PaymentMethod.Pix, "  Aluguel  ");

    [Fact]
    public void Create_normalizes_currency_and_description() =>
        Assert.Equal(("BRL", "Aluguel"), (Details().Currency, Details().Description));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10.123)]
    public void Create_rejects_invalid_amounts(decimal amount) =>
        Assert.Throws<DomainException>(() => Details(amount));

    [Fact]
    public void Amend_without_changes_is_rejected() =>
        Assert.Throws<DomainException>(() => PaymentRules.EnsureChanged(Details(), Details()));

    [Fact]
    public void Delete_requires_a_reason()
    {
        Assert.Throws<DomainException>(() => PaymentRules.RequireDeletionReason("  "));
        Assert.Equal("duplicado", PaymentRules.RequireDeletionReason(" duplicado "));
    }

    [Fact]
    public void Customer_is_required() =>
        Assert.Throws<DomainException>(() => PaymentRules.EnsureCustomer(Guid.Empty));
}
