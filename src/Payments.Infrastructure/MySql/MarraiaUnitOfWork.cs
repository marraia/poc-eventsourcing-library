using Payments.Application.Abstractions;
using MarraiaUoW = Marraia.MySql.UoW.Interfaces.IUnitOfWork;

namespace Payments.Infrastructure.MySql;

/// <summary>
/// A transação da aplicação é a do Marraia.MySql, como nos sistemas existentes. A Marraia.EventSourcing
/// (ponte UseMarraiaMySql) enxerga essa mesma transação e grava o evento dentro dela.
/// </summary>
internal sealed class MarraiaUnitOfWork(MarraiaUoW unitOfWork) : IUnitOfWork
{
    public ITransaction Begin() => new Transaction(unitOfWork.BeginTransaction());

    private sealed class Transaction(Marraia.MySql.UoW.UnitOfWork inner) : ITransaction
    {
        private bool _committed;

        public void Commit() => _committed = inner.Commit();

        public void Dispose()
        {
            if (!_committed)
                inner.Rollback();
            inner.Dispose();
        }
    }
}
