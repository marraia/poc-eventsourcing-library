using Payments.Application.Payments;
using Payments.Domain.Payments;

namespace Payments.Application.Abstractions;

/// <summary>
/// A tabela payments, como o sistema já a usa hoje: estado atual, DELETE físico, sem coluna de versão.
/// As gravações acontecem dentro da transação aberta por <see cref="IUnitOfWork"/>.
/// </summary>
public interface IPaymentsTable
{
    Task<PaymentState?> GetAsync(Guid paymentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PaymentState>> ListByCustomerAsync(Guid customerId, CancellationToken cancellationToken);
    Task InsertAsync(PaymentState payment, CancellationToken cancellationToken);
    Task UpdateAsync(Guid paymentId, PaymentDetails details, CancellationToken cancellationToken);
    Task DeleteAsync(Guid paymentId, CancellationToken cancellationToken);
}

/// <summary>Transação da aplicação (implementada com o IUnitOfWork do Marraia.MySql).</summary>
public interface IUnitOfWork
{
    ITransaction Begin();
}

/// <summary>Sem <see cref="Commit"/>, o Dispose desfaz tudo: a linha da tabela e o evento.</summary>
public interface ITransaction : IDisposable
{
    void Commit();
}
