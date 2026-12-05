using Dapper;
using Marraia.MySql.Repositories.Interfaces;

namespace Payments.Infrastructure.Legacy;

/// <summary>
/// SOMENTE PARA DEMONSTRAÇÃO: faz o que um processo legado faria — SQL direto na tabela payments,
/// sem passar pela API e sem gravar evento. A Marraia.EventSourcing detecta e registra no histórico
/// (reconciliação periódica ou SyncAsync no próximo comando). Só é exposto em desenvolvimento.
/// </summary>
public sealed class LegacyProcessSimulator(IDbConnectionFactory connections)
{
    public async Task<bool> UpdateAmountAsync(Guid paymentId, decimal amount, CancellationToken cancellationToken)
    {
        using var connection = connections.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE payments SET amount = @amount WHERE payment_id = @paymentId",
            new { paymentId = paymentId.ToString(), amount }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> DeleteAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        using var connection = connections.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM payments WHERE payment_id = @paymentId",
            new { paymentId = paymentId.ToString() }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<Guid> InsertAsync(Guid customerId, decimal amount, string description, CancellationToken cancellationToken)
    {
        var paymentId = Guid.NewGuid();
        using var connection = connections.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments (payment_id, customer_id, amount, currency, payment_date, method, description, cost_center)
            VALUES (@paymentId, @customerId, @amount, 'BRL', CURRENT_DATE, 'BankSlip', @description, 'CC-LEGADO')
            """, new { paymentId = paymentId.ToString(), customerId = customerId.ToString(), amount, description },
            cancellationToken: cancellationToken));
        return paymentId;
    }
}
