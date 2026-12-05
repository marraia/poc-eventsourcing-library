using System.Data;
using Dapper;
using Marraia.MySql.Repositories.Interfaces;
using Marraia.MySql.UoW.Interfaces;
using Payments.Application.Invoices;
using Payments.Domain.Invoices;

namespace Payments.Infrastructure.Invoices;

/// <summary>Repositório "de sempre" da tabela invoices (Dapper + Marraia.MySql). Não sabe nada de eventos.</summary>
internal sealed class InvoicesTable(IDbConnectionFactory connections, ITransactionBase transactions) : IInvoicesTable
{
    private const string Columns = "invoice_id AS InvoiceId, customer_id AS CustomerId, number AS Number, total AS Total, " +
                                   "due_date AS DueDate, status AS Status";

    public async Task<InvoiceState?> GetAsync(long invoiceId, CancellationToken ct) =>
        (await QueryAsync(c => c.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            $"SELECT {Columns} FROM invoices WHERE invoice_id = @invoiceId", new { invoiceId }, transactions.GetDbTransaction(), cancellationToken: ct))))?.ToState();

    public async Task<IReadOnlyList<InvoiceState>> ListByCustomerAsync(Guid customerId, CancellationToken ct) =>
        (await QueryAsync(c => c.QueryAsync<Row>(new CommandDefinition(
            $"SELECT {Columns} FROM invoices WHERE customer_id = @id ORDER BY due_date DESC", new { id = customerId.ToString() },
            transactions.GetDbTransaction(), cancellationToken: ct)))).Select(r => r.ToState()).ToList();

    public async Task<long> InsertAsync(Guid customerId, string number, decimal total, DateOnly dueDate, CancellationToken ct)
    {
        var tx = RequireTransaction();
        // AUTO_INCREMENT: o id só existe depois do INSERT; LAST_INSERT_ID() é da própria conexão (seguro com concorrência).
        return await tx.Connection!.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO invoices (customer_id, number, total, due_date, status) VALUES (@customerId, @number, @total, @dueDate, 'Open');
            SELECT LAST_INSERT_ID();
            """, new { customerId = customerId.ToString(), number, total, dueDate = dueDate.ToDateTime(TimeOnly.MinValue) }, tx, cancellationToken: ct));
    }

    public Task UpdateAsync(long invoiceId, decimal total, DateOnly dueDate, InvoiceStatus status, CancellationToken ct) =>
        RequireTransaction().Connection!.ExecuteAsync(new CommandDefinition(
            "UPDATE invoices SET total = @total, due_date = @dueDate, status = @status WHERE invoice_id = @invoiceId",
            new { invoiceId, total, dueDate = dueDate.ToDateTime(TimeOnly.MinValue), status = status.ToString() }, RequireTransaction(), cancellationToken: ct));

    public Task DeleteAsync(long invoiceId, CancellationToken ct) =>
        RequireTransaction().Connection!.ExecuteAsync(new CommandDefinition(
            "DELETE FROM invoices WHERE invoice_id = @invoiceId", new { invoiceId }, RequireTransaction(), cancellationToken: ct));

    private IDbTransaction RequireTransaction() => transactions.GetDbTransaction()
        ?? throw new InvalidOperationException("Gravação em invoices fora de uma transação: use IUnitOfWork.Begin().");

    private async Task<T> QueryAsync<T>(Func<IDbConnection, Task<T>> query)
    {
        if (transactions.GetDbTransaction() is { Connection: not null } tx)
            return await query(tx.Connection);
        using var connection = connections.CreateConnection();
        connection.Open();
        return await query(connection);
    }

    private sealed class Row
    {
        public long InvoiceId { get; init; }
        public Guid CustomerId { get; init; }
        public string Number { get; init; } = null!;
        public decimal Total { get; init; }
        public DateOnly DueDate { get; init; }
        public string Status { get; init; } = null!;

        public InvoiceState ToState() => new(InvoiceId, CustomerId, Number, Total, DueDate, Enum.Parse<InvoiceStatus>(Status));
    }
}
