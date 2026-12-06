import { useState, type FormEvent } from 'react'
import { ApiError } from '../../api/client'
import type { Order } from '../../api/types'
import { useSession } from '../../app/session'
import { useToast } from '../../app/toasts'
import { ChangeBadge, SourceBadge, StatusBadge } from '../../components/ChangeBadge'
import { ChangeList } from '../../components/ChangeList'
import { Empty, ErrorBox, Loading } from '../../components/Feedback'
import { Modal } from '../../components/Modal'
import { formatDateTime, formatMoney, ORDER_STATUS_LABELS } from '../../lib/format'
import { useAsync } from '../../lib/useAsync'

/**
 * Pedidos: modo Event Sourcing puro. Não existe tabela com o estado do pedido: ele é reconstruído a partir dos
 * eventos (IAggregateRepository<Order, Guid>). A lista vem da projeção orders_read, que a biblioteca atualiza na
 * mesma transação dos eventos e que pode ser reconstruída.
 */
export function OrdersPage() {
  const { api, customerId, dataVersion, notifyDataChanged } = useSession()
  const notify = useToast()
  const [selected, setSelected] = useState<string>()
  const [placing, setPlacing] = useState(false)
  const orders = useAsync(() => api.orders.list(customerId), [api, customerId, dataVersion])

  async function rebuild() {
    try {
      const r = await api.orders.rebuildProjection()
      notifyDataChanged()
      notify('success', `Projeção reconstruída: ${r.rebuilt} pedido(s)`, 'A tabela orders_read foi reescrita a partir dos eventos.')
    } catch (err) {
      notify('error', 'Falha ao reconstruir', (err as Error).message)
    }
  }

  return (
    <div className="split">
      <aside className="panel list-panel">
        <div className="panel-toolbar">
          <h2>Pedidos</h2>
          <button className="button primary small" onClick={() => setPlacing(true)}>+ Novo pedido</button>
        </div>
        <div className="mode-note">
          <strong>Modo Event Sourcing puro.</strong> Não há tabela <code>orders</code>: o pedido é a soma dos seus eventos
          (<code>stream_type = 'order'</code>). Esta lista vem da projeção <code>orders_read</code>, que pode ser apagada e{' '}
          <button className="link-button" onClick={rebuild}>reconstruída a partir dos eventos</button>.
        </div>

        {orders.error && <ErrorBox error={orders.error} />}
        {!orders.data && !orders.error && <Loading />}
        {orders.data?.length === 0 && <Empty title="Nenhum pedido para este cliente"><p>Crie um pedido para começar.</p></Empty>}
        {orders.data && orders.data.length > 0 && (
          <ul className="payment-list">
            {orders.data.map((o) => (
              <li key={o.orderId}>
                <button className={`payment-item ${o.orderId === selected ? 'selected' : ''} ${o.isDeleted ? 'is-deleted' : ''}`}
                  onClick={() => setSelected(o.orderId)}>
                  <div className="payment-item-main">
                    <span className="payment-desc">{o.description}</span>
                    <span className="payment-amount">{formatMoney(o.total)}</span>
                  </div>
                  <div className="payment-item-meta">
                    <span>{o.itemCount} item(ns) · {ORDER_STATUS_LABELS[o.status]}</span>
                    <span className="meta-right">
                      <span className="version-pill">v{o.version}</span>
                      <StatusBadge deleted={o.isDeleted} />
                    </span>
                  </div>
                </button>
              </li>
            ))}
          </ul>
        )}
      </aside>

      <main className="panel detail-panel">
        {selected
          ? <OrderDetail key={selected} orderId={selected} />
          : <Empty title="Selecione um pedido"><p>Veja os eventos do pedido, o estado em cada versão e o diff entre elas.</p></Empty>}
      </main>

      {placing && <PlaceDialog onClose={() => setPlacing(false)} onPlaced={(id) => { setPlacing(false); setSelected(id) }} />}
    </div>
  )
}

type Action = 'addItem' | 'removeItem' | 'ship' | 'cancel' | 'delete' | 'restore'
const ACTION_LABELS: Record<Action, string> = {
  addItem: 'Adicionar item', removeItem: 'Remover item', ship: 'Enviar', cancel: 'Cancelar pedido', delete: 'Excluir', restore: 'Restaurar',
}

function OrderDetail({ orderId }: { orderId: string }) {
  const { api, dataVersion } = useSession()
  const [action, setAction] = useState<{ kind: Action; sku?: string } | null>(null)
  const [version, setVersion] = useState<number>()
  const history = useAsync(() => api.orders.history(orderId), [api, orderId, dataVersion])
  const atVersion = useAsync(() => (version ? api.orders.get(orderId, version) : Promise.resolve(undefined)), [api, orderId, version, dataVersion])

  if (history.error) return <ErrorBox error={history.error} />
  if (!history.data) return <Loading />
  const order = history.data.current
  const shown = version && atVersion.data ? atVersion.data : order
  const open = !order.isDeleted && order.status === 'Open'

  return (
    <section className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>{order.description}</h2>
            <StatusBadge deleted={order.isDeleted} />
          </div>
          <div className="detail-sub">
            <span className="amount-lg">{formatMoney(order.total)}</span>
            <span>{ORDER_STATUS_LABELS[order.status]}</span>
            <span className="muted">versão {order.version} · {order.orderId}</span>
          </div>
        </div>
        <div className="detail-actions">
          {order.isDeleted
            ? <button className="button primary" onClick={() => setAction({ kind: 'restore' })}>Restaurar</button>
            : <>
                {open && <>
                  <button className="button secondary" onClick={() => setAction({ kind: 'addItem' })}>+ Item</button>
                  <button className="button secondary" onClick={() => setAction({ kind: 'ship' })}>Enviar</button>
                  <button className="button secondary" onClick={() => setAction({ kind: 'cancel' })}>Cancelar</button>
                </>}
                {order.status !== 'Shipped' &&
                  <button className="button danger-outline" onClick={() => setAction({ kind: 'delete' })}>Excluir</button>}
              </>}
        </div>
      </header>

      <div className="time-travel">
        <label className="inline">
          Estado na versão
          <input type="range" min={1} max={order.version} value={version ?? order.version}
            onChange={(e) => setVersion(Number(e.target.value) === order.version ? undefined : Number(e.target.value))} />
          <b>v{version ?? order.version}</b>
        </label>
        <span className="muted small">
          {version
            ? <>reconstruído reaplicando os eventos 1 a {version} (<code>FindAtVersionAsync</code>)</>
            : <>estado atual, reconstruído de todos os eventos (<code>FindAsync</code>)</>}
        </span>
      </div>

      <table className="lines">
        <thead><tr><th>SKU</th><th>Qtd</th><th>Preço</th><th>Total</th><th /></tr></thead>
        <tbody>
          {(shown.lines ?? []).length === 0 && <tr><td colSpan={5} className="muted">Sem itens nesta versão.</td></tr>}
          {(shown.lines ?? []).map((l) => (
            <tr key={l.sku}>
              <td><code>{l.sku}</code></td>
              <td>{l.quantity}</td>
              <td>{formatMoney(l.unitPrice)}</td>
              <td>{formatMoney(l.total)}</td>
              <td>{open && !version &&
                <button className="link-button" onClick={() => setAction({ kind: 'removeItem', sku: l.sku })}>remover</button>}</td>
            </tr>
          ))}
        </tbody>
        <tfoot><tr><td colSpan={3}>Total na v{shown.version}</td><td><b>{formatMoney(shown.total)}</b></td><td /></tr></tfoot>
      </table>

      <p className="tab-hint">
        Cada linha é um evento em <code>es_events</code>. O evento guarda só o fato (sem cópia de linha, ao contrário de
        pagamentos e faturas); o diff vem de reaplicar os eventos e comparar o <code>ToState()</code> de cada versão.
      </p>
      <ol className="timeline">
        {[...history.data.entries].reverse().map((e) => (
          <li key={e.version} className={`timeline-item t-${e.changeType.toLowerCase()}`}>
            <div className="timeline-head">
              <span className="version">v{e.version}</span>
              <ChangeBadge type={e.changeType} />
              <SourceBadge source={e.source} />
              <code className="small">{e.eventType}</code>
              <span className="muted small">por <b>{e.performedBy}</b> · {formatDateTime(e.occurredAt)}</span>
            </div>
            {e.reason && <div className="reason">Motivo: <b>{e.reason}</b></div>}
            <ChangeList changes={e.changes} />
            <details className="raw-event">
              <summary><span className="muted small">evento gravado</span></summary>
              <pre>{JSON.stringify(JSON.parse(e.data), null, 2)}</pre>
            </details>
          </li>
        ))}
      </ol>

      {action && <ActionDialog action={action.kind} sku={action.sku} order={order} onClose={() => setAction(null)} />}
    </section>
  )
}

function ActionDialog({ action, sku, order, onClose }: { action: Action; sku?: string; order: Order; onClose: () => void }) {
  const { api, notifyDataChanged } = useSession()
  const notify = useToast()
  const [itemSku, setItemSku] = useState(sku ?? '')
  const [quantity, setQuantity] = useState('1')
  const [price, setPrice] = useState('')
  const [reason, setReason] = useState('')
  const [error, setError] = useState<Error>()
  const reasonRequired = action === 'cancel' || action === 'delete'
  const withReason = action !== 'addItem' && action !== 'ship'

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(undefined)
    try {
      const r = reason.trim() || null
      const result =
        action === 'addItem' ? await api.orders.addItem(order.orderId, itemSku, Number(quantity), Number(price.replace(',', '.')), order.version)
        : action === 'removeItem' ? await api.orders.removeItem(order.orderId, itemSku, r, order.version)
        : await api.orders.action(order.orderId, action, r, order.version)
      notifyDataChanged()
      notify('success', `${ACTION_LABELS[action]}: versão ${result.version}`, order.description)
      onClose()
    } catch (err) {
      setError(err as Error)
    }
  }

  return (
    <Modal title={`${ACTION_LABELS[action]} · ${order.description}`} subtitle={<>A partir da <b>versão {order.version}</b></>}
      onClose={onClose}
      footer={<>
        <span className="spacer" />
        <button type="button" className="button secondary" onClick={onClose}>Voltar</button>
        <button type="submit" form="order-action" className={`button ${action === 'delete' ? 'danger' : 'primary'}`}>{ACTION_LABELS[action]}</button>
      </>}>
      <form id="order-action" className="form-grid" onSubmit={submit}>
        {action === 'addItem' && <>
          <label>SKU<input required value={itemSku} onChange={(e) => setItemSku(e.target.value)} placeholder="CANETA" /></label>
          <label>Quantidade<input required type="number" min={1} value={quantity} onChange={(e) => setQuantity(e.target.value)} /></label>
          <label>Preço unitário<input required inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} placeholder="2.50" /></label>
        </>}
        {action === 'removeItem' && <p className="span-2">Remover <code>{itemSku}</code> do pedido.</p>}
        {withReason && (
          <label className="span-2">
            Motivo {reasonRequired ? '(obrigatório)' : <span className="muted">(opcional)</span>}
            <input required={reasonRequired} value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
        )}
        {action === 'delete' && (
          <p className="span-2 muted small">
            Em Event Sourcing nada é apagado: é gravado o evento <code>order-deleted</code>. O pedido sai da projeção
            <code> orders_read</code>, continua inteiro no event store, e Restaurar é outro evento.
          </p>
        )}
      </form>
      {error && (
        <div className={`error-box ${error instanceof ApiError && error.isConflict ? 'conflict' : ''}`} role="alert">
          <strong>{error instanceof ApiError ? `${error.status} · ${error.title}` : 'Erro'}</strong>
          <div>{error.message}</div>
        </div>
      )}
    </Modal>
  )
}

function PlaceDialog({ onClose, onPlaced }: { onClose: () => void; onPlaced: (id: string) => void }) {
  const { api, customerId, userId, notifyDataChanged } = useSession()
  const notify = useToast()
  const [description, setDescription] = useState('')
  const [error, setError] = useState<Error>()

  async function submit(e: FormEvent) {
    e.preventDefault()
    try {
      const result = await api.orders.place(customerId, description)
      notifyDataChanged()
      notify('success', 'Pedido criado', 'Evento order-placed gravado (versão 1). Não existe linha em tabela de estado.')
      onPlaced(result.orderId)
    } catch (err) {
      setError(err as Error)
    }
  }

  return (
    <Modal title="Novo pedido" subtitle={<>Será gravado como <b>{userId}</b></>} onClose={onClose}
      footer={<>
        <span className="spacer" />
        <button type="button" className="button secondary" onClick={onClose}>Voltar</button>
        <button type="submit" form="order-place" className="button primary">Criar</button>
      </>}>
      <form id="order-place" className="form-grid" onSubmit={submit}>
        <label className="span-2">Descrição<input required value={description} onChange={(e) => setDescription(e.target.value)}
          placeholder="Material de escritório" /></label>
      </form>
      {error && <ErrorBox error={error} />}
    </Modal>
  )
}
