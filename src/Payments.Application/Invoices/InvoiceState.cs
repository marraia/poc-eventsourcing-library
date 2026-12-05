using Payments.Domain.Invoices;

namespace Payments.Application.Invoices;

/// <summary>
/// Uma linha da tabela invoices, nas colunas que entram no histórico. É o <c>TState</c> do segundo journal
/// ("invoice"): cada tabela tem o seu tipo de estado, e a biblioteca resolve journal e histórico por ele.
/// </summary>
/// <remarks>A chave é <c>long</c> porque a tabela usa BIGINT AUTO_INCREMENT. A coluna notes fica de fora de propósito.</remarks>
public sealed record InvoiceState(
    long InvoiceId,
    Guid CustomerId,
    string Number,
    decimal Total,
    DateOnly DueDate,
    InvoiceStatus Status);

/// <summary>A tabela invoices, como o sistema a usa: estado atual, DELETE físico, id gerado pelo banco.</summary>
public interface IInvoicesTable
{
    Task<InvoiceState?> GetAsync(long invoiceId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InvoiceState>> ListByCustomerAsync(Guid customerId, CancellationToken cancellationToken);
    /// <summary>INSERT e devolve o id gerado pelo AUTO_INCREMENT.</summary>
    Task<long> InsertAsync(Guid customerId, string number, decimal total, DateOnly dueDate, CancellationToken cancellationToken);
    Task UpdateAsync(long invoiceId, decimal total, DateOnly dueDate, InvoiceStatus status, CancellationToken cancellationToken);
    Task DeleteAsync(long invoiceId, CancellationToken cancellationToken);
}
