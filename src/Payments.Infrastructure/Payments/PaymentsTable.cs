using System.Data;
using Dapper;
using Marraia.MySql.Repositories.Interfaces;
using Marraia.MySql.UoW.Interfaces;
using Payments.Application.Abstractions;
using Payments.Application.Payments;
using Payments.Domain.Payments;

namespace Payments.Infrastructure.Payments;

/// <summary>
/// O repositório "de sempre" da tabela payments (Dapper + Marraia.MySql). Não sabe nada de eventos:
/// quem registra o histórico é o handler, chamando a Marraia.EventSourcing na mesma transação.
/// </summary>
internal sealed class PaymentsTable(IDbConnectionFactory connections, ITransactionBase transactions) : IPaymentsTable
{
    private const string Columns = "payment_id AS PaymentId, customer_id AS CustomerId, amount AS Amount, currency AS Currency, " +
                                   "payment_date AS PaymentDate, method AS Method, description AS Description";

    public async Task<PaymentState?> GetAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        var row = await QueryAsync(c => c.QuerySingleOrDefaultAsync<Row>(Command(
            $"SELECT {Columns} FROM payments WHERE payment_id = @id", new { id = paymentId.ToString() }, cancellationToken)));
        return row?.ToState();
    }

    public async Task<IReadOnlyList<PaymentState>> ListByCustomerAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(c => c.QueryAsync<Row>(Command(
            $"SELECT {Columns} FROM payments WHERE customer_id = @id ORDER BY payment_date DESC", new { id = customerId.ToString() }, cancellationToken)));
        return rows.Select(r => r.ToState()).ToList();
    }

    public Task InsertAsync(PaymentState p, CancellationToken cancellationToken) => ExecuteAsync("""
        INSERT INTO payments (payment_id, customer_id, amount, currency, payment_date, method, description)
        VALUES (@PaymentId, @CustomerId, @Amount, @Currency, @PaymentDate, @Method, @Description)
        """, new
        {
            PaymentId = p.PaymentId.ToString(), CustomerId = p.CustomerId.ToString(), p.Amount, p.Currency,
            PaymentDate = AsDate(p.PaymentDate), Method = p.Method.ToString(), p.Description,
        }, cancellationToken);

    public Task UpdateAsync(Guid paymentId, PaymentDetails d, CancellationToken cancellationToken) => ExecuteAsync("""
        UPDATE payments SET amount = @Amount, currency = @Currency, payment_date = @PaymentDate, method = @Method, description = @Description
        WHERE payment_id = @Id
        """, new { Id = paymentId.ToString(), d.Amount, d.Currency, PaymentDate = AsDate(d.PaymentDate), Method = d.Method.ToString(), d.Description }, cancellationToken);

    public Task DeleteAsync(Guid paymentId, CancellationToken cancellationToken) =>
        ExecuteAsync("DELETE FROM payments WHERE payment_id = @Id", new { Id = paymentId.ToString() }, cancellationToken);

    // O MySql.Data formata DateOnly com a cultura do sistema (ex.: 05/11/2026 em pt-BR); DateTime é enviado como data.
    private static DateTime AsDate(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);

    // Escrita: sempre dentro da transação aberta pelo IUnitOfWork (a mesma em que o evento é gravado).
    private async Task ExecuteAsync(string sql, object args, CancellationToken ct)
    {
        var tx = transactions.GetDbTransaction()
            ?? throw new InvalidOperationException("Gravação em payments fora de uma transação: use IUnitOfWork.Begin().");
        await tx.Connection!.ExecuteAsync(new CommandDefinition(sql, args, tx, cancellationToken: ct));
    }

    // Leitura: dentro da transação, se houver (vê o que acabou de ser gravado); senão, conexão própria.
    private async Task<T> QueryAsync<T>(Func<IDbConnection, Task<T>> query)
    {
        if (transactions.GetDbTransaction() is { Connection: not null } tx)
            return await query(tx.Connection);   // o Dapper não fecha uma conexão que já estava aberta
        using var connection = connections.CreateConnection();
        connection.Open();
        return await query(connection);
    }

    private CommandDefinition Command(string sql, object args, CancellationToken ct) =>
        new(sql, args, transactions.GetDbTransaction(), cancellationToken: ct);

    private sealed class Row
    {
        // O MySql.Data entrega colunas CHAR(36) como Guid.
        public Guid PaymentId { get; init; }
        public Guid CustomerId { get; init; }
        public decimal Amount { get; init; }
        public string Currency { get; init; } = null!;
        public DateOnly PaymentDate { get; init; }
        public string Method { get; init; } = null!;
        public string? Description { get; init; }

        public PaymentState ToState() => new(PaymentId, CustomerId, Amount, Currency, PaymentDate,
            Enum.Parse<PaymentMethod>(Method), Description);
    }
}
