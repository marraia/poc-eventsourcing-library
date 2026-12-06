import { useState } from 'react'
import { EventStoreBadge } from './EventStoreBadge'
import { DEMO_CUSTOMER_ID, DEMO_USERS, useSession } from './session'

export type Page = 'payments' | 'invoices' | 'orders' | 'audit'

interface Props {
  page: Page
  onNavigate: (page: Page) => void
}

export function Header({ page, onNavigate }: Props) {
  const { userId, setUserId, customerId, setCustomerId } = useSession()
  const [customerDraft, setCustomerDraft] = useState(customerId)
  const [lastCustomer, setLastCustomer] = useState(customerId)

  // Mantém o campo em sincronia quando o cliente muda por fora (ex.: cenário de exemplo).
  if (customerId !== lastCustomer) {
    setLastCustomer(customerId)
    setCustomerDraft(customerId)
  }

  const applyCustomer = () => {
    const id = customerDraft.trim()
    if (/^[0-9a-f-]{36}$/i.test(id)) setCustomerId(id)
    else setCustomerDraft(customerId)
  }

  return (
    <header className="app-header">
      <div className="brand">
        <span className="logo" aria-hidden>⟲</span>
        <div>
          <strong>Pagamentos</strong>
          <span className="muted small">Event Sourcing · POC</span>
        </div>
      </div>

      <nav className="main-nav">
        <button className={page === 'payments' ? 'active' : ''} onClick={() => onNavigate('payments')}>Pagamentos</button>
        <button className={page === 'invoices' ? 'active' : ''} onClick={() => onNavigate('invoices')}
          title="Segunda tabela no mesmo event store (chave AUTO_INCREMENT)">Faturas</button>
        <button className={page === 'orders' ? 'active' : ''} onClick={() => onNavigate('orders')}
          title="Modo Event Sourcing puro: sem tabela de estado, o pedido vem dos eventos">Pedidos <span className="nav-tag">ES</span></button>
        <button className={page === 'audit' ? 'active' : ''} onClick={() => onNavigate('audit')}>Auditoria do cliente</button>
      </nav>

      <div className="session">
        <EventStoreBadge />
        <label className="inline" title="Vai no header X-User-Id e fica gravado em metadata.performedBy">
          Agindo como
          <select value={userId} onChange={(e) => setUserId(e.target.value)}>
            {DEMO_USERS.map((u) => <option key={u} value={u}>{u}</option>)}
          </select>
        </label>
        <label className="inline customer">
          Cliente
          <input value={customerDraft} onChange={(e) => setCustomerDraft(e.target.value)} onBlur={applyCustomer}
            onKeyDown={(e) => e.key === 'Enter' && applyCustomer()} spellCheck={false} />
        </label>
        <button className="button ghost small" title="Começar com um cliente vazio" onClick={() => setCustomerId(crypto.randomUUID())}>Novo</button>
        {customerId !== DEMO_CUSTOMER_ID && (
          <button className="button ghost small" title="Voltar ao cliente de demonstração" onClick={() => setCustomerId(DEMO_CUSTOMER_ID)}>Demo</button>
        )}
      </div>
    </header>
  )
}
