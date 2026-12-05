import { useState, type FormEvent } from 'react'
import { ApiError } from '../../api/client'
import type { Invoice } from '../../api/types'
import { useSession } from '../../app/session'
import { useToast } from '../../app/toasts'
import { ChangeBadge, SourceBadge, StatusBadge } from '../../components/ChangeBadge'
import { ChangeList } from '../../components/ChangeList'
import { Empty, ErrorBox, Loading } from '../../components/Feedback'
import { Modal } from '../../components/Modal'
import { formatDate, formatDateTime, formatMoney, INVOICE_STATUS_LABELS, todayIso } from '../../lib/format'
import { useAsync } from '../../lib/useAsync'

/**
 * Faturas: a segunda tabela no mesmo event store. Mesmo padrão dos pagamentos (tabela legada + RecordAsync na
 * mesma transação), com chave BIGINT AUTO_INCREMENT. O histórico vem de IEventHistory<InvoiceState, long>.
 */
export function InvoicesPage() {
  const { api, customerId, dataVersion } = useSession()
  const [selected, setSelected] = useState<number>()
  const [issuing, setIssuing] = useState(false)
  const invoices = useAsync(() => api.invoices.list(customerId), [api, customerId, dataVersion])

  return (
    <div className="split">
      <aside className="panel list-panel">
        <div className="panel-toolbar">
          <h2>Faturas</h2>
          <button className="button primary small" onClick={() => setIssuing(true)}>+ Emitir</button>
        </div>
        <p className="muted small">
          Tabela <code>invoices</code>, chave <code>BIGINT AUTO_INCREMENT</code>. Os eventos ficam nas mesmas tabelas{' '}
          <code>es_*</code> dos pagamentos, com <code>stream_type = 'invoice'</code>.
        </p>

        {invoices.error && <ErrorBox error={invoices.error} />}
        {!invoices.data && !invoices.error && <Loading />}
        {invoices.data?.length === 0 && <Empty title="Nenhuma fatura para este cliente"><p>Emita uma fatura para começar.</p></Empty>}
        {invoices.data && invoices.data.length > 0 && (
          <ul className="payment-list">
            {invoices.data.map((i) => (
              <li key={i.invoiceId}>
                <button className={`payment-item ${i.invoiceId === selected ? 'selected' : ''} ${i.isDeleted ? 'is-deleted' : ''}`}
                  onClick={() => setSelected(i.invoiceId)}>
                  <div className="payment-item-main">
                    <span className="payment-desc">{i.number}</span>
                    <span className="payment-amount">{formatMoney(i.total)}</span>
                  </div>
                  <div className="payment-item-meta">
                    <span>id {i.invoiceId} · vence {formatDate(i.dueDate)} · {INVOICE_STATUS_LABELS[i.status]}</span>
                    <span className="meta-right">
                      <span className="version-pill">v{i.version}</span>
                      <StatusBadge deleted={i.isDeleted} />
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
          ? <InvoiceDetail key={selected} invoiceId={selected} />
          : <Empty title="Selecione uma fatura"><p>Veja o histórico de eventos da fatura, com o diff de cada versão.</p></Empty>}
      </main>

      {issuing && <IssueDialog onClose={() => setIssuing(false)} onIssued={(id) => { setIssuing(false); setSelected(id) }} />}
    </div>
  )
}

type Action = 'amend' | 'pay' | 'cancel' | 'delete' | 'restore'
const ACTION_LABELS: Record<Action, string> = {
  amend: 'Alterar', pay: 'Marcar como paga', cancel: 'Cancelar fatura', delete: 'Excluir', restore: 'Restaurar',
}

function InvoiceDetail({ invoiceId }: { invoiceId: number }) {
  const { api, dataVersion } = useSession()
  const [action, setAction] = useState<Action | null>(null)
  const history = useAsync(() => api.invoices.history(invoiceId), [api, invoiceId, dataVersion])

  if (history.error) return <ErrorBox error={history.error} />
  if (!history.data) return <Loading />
  const inv = history.data.current

  return (
    <section className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>{inv.number}</h2>
            <StatusBadge deleted={inv.isDeleted} />
          </div>
          <div className="detail-sub">
            <span className="amount-lg">{formatMoney(inv.total)}</span>
            <span>vence {formatDate(inv.dueDate)} · {INVOICE_STATUS_LABELS[inv.status]}</span>
            <span className="muted">id {inv.invoiceId} (AUTO_INCREMENT) · versão {inv.version}</span>
          </div>
        </div>
        <div className="detail-actions">
          {inv.isDeleted
            ? <button className="button primary" onClick={() => setAction('restore')}>Restaurar</button>
            : <>
                {inv.status === 'Open' && <>
                  <button className="button secondary" onClick={() => setAction('amend')}>Alterar</button>
                  <button className="button secondary" onClick={() => setAction('pay')}>Pagar</button>
                  <button className="button secondary" onClick={() => setAction('cancel')}>Cancelar</button>
                </>}
                <button className="button danger-outline" onClick={() => setAction('delete')}>Excluir</button>
              </>}
        </div>
      </header>

      <p className="tab-hint">
        Histórico vindo do mesmo event store dos pagamentos, lido com <code>IEventHistory&lt;InvoiceState, long&gt;</code>.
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
          </li>
        ))}
      </ol>

      {action && <ActionDialog action={action} invoice={inv} onClose={() => setAction(null)} />}
    </section>
  )
}

function ActionDialog({ action, invoice, onClose }: { action: Action; invoice: Invoice; onClose: () => void }) {
  const { api, notifyDataChanged } = useSession()
  const notify = useToast()
  const [total, setTotal] = useState(String(invoice.total))
  const [dueDate, setDueDate] = useState(invoice.dueDate)
  const [reason, setReason] = useState('')
  const [error, setError] = useState<Error>()
  const reasonRequired = action === 'cancel' || action === 'delete'

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(undefined)
    try {
      const r = reason.trim() || null
      const result = action === 'amend'
        ? await api.invoices.amend(invoice.invoiceId, Number(total.replace(',', '.')), dueDate, r, invoice.version)
        : await api.invoices.action(invoice.invoiceId, action, r, invoice.version)
      notifyDataChanged()
      notify('success', `${ACTION_LABELS[action]}: versão ${result.version}`, invoice.number)
      onClose()
    } catch (err) {
      setError(err as Error)
    }
  }

  return (
    <Modal title={`${ACTION_LABELS[action]} · ${invoice.number}`} subtitle={<>A partir da <b>versão {invoice.version}</b></>}
      onClose={onClose}
      footer={<>
        <span className="spacer" />
        <button type="button" className="button secondary" onClick={onClose}>Voltar</button>
        <button type="submit" form="invoice-action" className={`button ${action === 'delete' ? 'danger' : 'primary'}`}>{ACTION_LABELS[action]}</button>
      </>}>
      <form id="invoice-action" className="form-grid" onSubmit={submit}>
        {action === 'amend' && <>
          <label>Total<input required inputMode="decimal" value={total} onChange={(e) => setTotal(e.target.value)} /></label>
          <label>Vencimento<input required type="date" value={dueDate} onChange={(e) => setDueDate(e.target.value)} /></label>
        </>}
        {action !== 'pay' && (
          <label className="span-2">
            Motivo {reasonRequired ? '(obrigatório)' : <span className="muted">(opcional)</span>}
            <input required={reasonRequired} value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
        )}
        {action === 'delete' && (
          <p className="span-2 muted small">
            A linha sai da tabela <code>invoices</code> (DELETE físico). O histórico guarda a cópia, inclusive a coluna
            <code> notes</code>, e Restaurar recria a linha com o mesmo id.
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

function IssueDialog({ onClose, onIssued }: { onClose: () => void; onIssued: (id: number) => void }) {
  const { api, customerId, userId, notifyDataChanged } = useSession()
  const notify = useToast()
  const [total, setTotal] = useState('')
  const [dueDate, setDueDate] = useState(todayIso())
  const [error, setError] = useState<Error>()

  async function submit(e: FormEvent) {
    e.preventDefault()
    try {
      const result = await api.invoices.issue(customerId, Number(total.replace(',', '.')), dueDate)
      notifyDataChanged()
      notify('success', `Fatura emitida com id ${result.invoiceId}`, 'O id veio do AUTO_INCREMENT e é o stream_id no event store.')
      onIssued(result.invoiceId)
    } catch (err) {
      setError(err as Error)
    }
  }

  return (
    <Modal title="Emitir fatura" subtitle={<>Será gravada como <b>{userId}</b></>} onClose={onClose}
      footer={<>
        <span className="spacer" />
        <button type="button" className="button secondary" onClick={onClose}>Voltar</button>
        <button type="submit" form="invoice-issue" className="button primary">Emitir</button>
      </>}>
      <form id="invoice-issue" className="form-grid" onSubmit={submit}>
        <label>Total<input required inputMode="decimal" placeholder="980.00" value={total} onChange={(e) => setTotal(e.target.value)} /></label>
        <label>Vencimento<input required type="date" value={dueDate} onChange={(e) => setDueDate(e.target.value)} /></label>
      </form>
      {error && <ErrorBox error={error} />}
    </Modal>
  )
}
