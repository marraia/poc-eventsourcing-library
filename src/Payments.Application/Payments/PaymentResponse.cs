using Payments.Domain.Payments;

namespace Payments.Application.Payments;

public sealed record PaymentResponse(
    Guid PaymentId,
    Guid CustomerId,
    int Version,
    decimal Amount,
    string Currency,
    DateOnly PaymentDate,
    PaymentMethod Method,
    string? Description,
    bool IsDeleted)
{
    public static PaymentResponse From(PaymentState s, long version, bool isDeleted) => new(
        s.PaymentId, s.CustomerId, (int)version, s.Amount, s.Currency, s.PaymentDate, s.Method, s.Description, isDeleted);
}

public sealed record PaymentCommandResult(Guid PaymentId, int Version);
