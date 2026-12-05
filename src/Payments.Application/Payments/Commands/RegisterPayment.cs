using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;
using Payments.Domain.Payments;
using Payments.Domain.Payments.Events;

namespace Payments.Application.Payments.Commands;

public sealed record RegisterPaymentCommand(
    Guid CustomerId,
    decimal Amount,
    string Currency,
    DateOnly PaymentDate,
    PaymentMethod Method,
    string? Description);

/// <summary>Inclusão: INSERT na tabela (como hoje) + evento, na mesma transação.</summary>
public sealed class RegisterPaymentHandler(IUnitOfWork unitOfWork, IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal)
{
    public async Task<PaymentCommandResult> HandleAsync(RegisterPaymentCommand command, CancellationToken cancellationToken)
    {
        PaymentRules.EnsureCustomer(command.CustomerId);
        var details = PaymentDetails.Create(command.Amount, command.Currency, command.PaymentDate, command.Method, command.Description);
        var payment = new PaymentState(Guid.CreateVersion7(), command.CustomerId,
            details.Amount, details.Currency, details.PaymentDate, details.Method, details.Description);

        using var transaction = unitOfWork.Begin();
        await payments.InsertAsync(payment, cancellationToken);
        var version = await journal.RecordAsync(payment.PaymentId, new PaymentRegistered(), cancellationToken: cancellationToken);
        transaction.Commit();

        return new PaymentCommandResult(payment.PaymentId, (int)version);
    }
}
