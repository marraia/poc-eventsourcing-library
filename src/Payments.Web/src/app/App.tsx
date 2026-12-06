import { useState } from 'react'
import { AuditPage } from '../features/audit/AuditPage'
import { InvoicesPage } from '../features/invoices/InvoicesPage'
import { OrdersPage } from '../features/orders/OrdersPage'
import { PaymentsPage } from '../features/payments/PaymentsPage'
import { Header, type Page } from './Header'
import { useSession } from './session'

interface Selection {
  customerId: string
  paymentId: string
}

export function App() {
  const { customerId } = useSession()
  const [page, setPage] = useState<Page>('payments')
  // A seleção pertence a um cliente: ao trocar de cliente ela deixa de valer sozinha.
  const [selection, setSelection] = useState<Selection>()
  const selectedId = selection?.customerId === customerId ? selection.paymentId : undefined

  const select = (paymentId: string | undefined, ofCustomer = customerId) =>
    setSelection(paymentId ? { customerId: ofCustomer, paymentId } : undefined)

  const openPayment = (paymentId: string) => {
    select(paymentId)
    setPage('payments')
  }

  return (
    <div className="app">
      <Header page={page} onNavigate={setPage} />
      {page === 'payments' && <PaymentsPage selectedId={selectedId} onSelect={select} />}
      {page === 'invoices' && <InvoicesPage key={customerId} />}
      {page === 'orders' && <OrdersPage key={customerId} />}
      {page === 'audit' && <AuditPage onOpenPayment={openPayment} />}
    </div>
  )
}
