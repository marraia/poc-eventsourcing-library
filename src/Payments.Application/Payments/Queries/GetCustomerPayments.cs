using Marraia.EventSourcing.History;
using Marraia.EventSourcing.Journal;
using Payments.Application.Abstractions;

namespace Payments.Application.Payments.Queries;

/// <summary>
/// Ativos: tabela payments (sempre atualizada), com a versão vinda do histórico.
/// Excluídos (opcional): não existem mais na tabela, então vêm do histórico.
/// </summary>
public sealed class GetCustomerPaymentsHandler(IPaymentsTable payments, IEventJournal<PaymentState, Guid> journal, IEventHistory<PaymentState, Guid> histories)
{
    public async Task<IReadOnlyList<PaymentResponse>> HandleAsync(Guid customerId, bool includeDeleted, CancellationToken cancellationToken)
    {
        var rows = await payments.ListByCustomerAsync(customerId, cancellationToken);
        var versions = await journal.GetVersionsAsync(rows.Select(r => r.PaymentId).ToList(), cancellationToken);
        var result = rows.Select(r => PaymentResponse.From(r, versions.GetValueOrDefault(r.PaymentId), isDeleted: false));

        if (includeDeleted)
        {
            var deleted = await histories.GetDeletedAsync(customerId.ToString(), cancellationToken);
            result = result.Concat(deleted.Select(h => PaymentResponse.From(h.Current.State!, h.Current.Version, isDeleted: true)));
        }

        return result.OrderByDescending(p => p.PaymentDate).ToList();
    }
}
