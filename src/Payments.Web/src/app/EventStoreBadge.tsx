import { useEffect, useState } from 'react'
import type { EventStoreStatus } from '../api/types'
import { useSession } from './session'

/**
 * Mostra onde os eventos estão sendo gravados (decisão de configuração: EventStore:Mode) e, com o event store em
 * outro banco, quantos eventos ainda estão na outbox a caminho dele.
 */
export function EventStoreBadge() {
  const { api } = useSession()
  const [status, setStatus] = useState<EventStoreStatus | null>(null)
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    let alive = true
    const load = () => api.eventStoreStatus()
      .then((s) => { if (alive) { setStatus(s); setFailed(false) } })
      .catch(() => { if (alive) setFailed(true) })
    load()
    const timer = setInterval(load, 2000)
    return () => { alive = false; clearInterval(timer) }
  }, [api])

  if (failed) return <span className="store-badge store-error">Event store: sem resposta</span>
  if (!status) return null

  if (status.mode === 'same-database') {
    return (
      <span className="store-badge" title={`Eventos em es_events no mesmo banco da tabela payments (${status.stateDatabase}), na mesma transação.`}>
        Eventos: <strong>mesmo banco</strong> <code>{status.stateDatabase}</code>
      </span>
    )
  }

  const pending = status.pendingInOutbox
  const tone = status.lastError ? 'store-error' : pending > 0 ? 'store-pending' : ''
  const title = [
    `Tabela payments e outbox em ${status.stateDatabase}; eventos (es_events) em ${status.eventLogDatabase}.`,
    pending > 0 ? `${pending} evento(s) na outbox, a caminho do event store.` : 'Outbox vazia: tudo entregue.',
    status.lastError ? `Último erro: ${status.lastError}` : '',
  ].filter(Boolean).join('\n')

  return (
    <span className={`store-badge ${tone}`} title={title}>
      Eventos: <strong>outro banco</strong> <code>{status.eventLogDatabase}</code>
      <span className="store-outbox">{pending === 0 ? 'outbox vazia' : `${pending} na outbox`}</span>
    </span>
  )
}

/**
 * Etiqueta para as telas que leem o histórico (ex.: comparar versões): só aparece quando o event store está em
 * outro banco, deixando claro que as versões comparadas vêm de lá, e não do banco da tabela payments.
 */
export function EventLogLocationTag() {
  const { api } = useSession()
  const [status, setStatus] = useState<EventStoreStatus | null>(null)

  useEffect(() => {
    let alive = true
    api.eventStoreStatus().then((s) => { if (alive) setStatus(s) }).catch(() => {})
    return () => { alive = false }
  }, [api])

  if (!status || status.mode === 'same-database') return null

  return (
    <span
      className="store-badge store-remote"
      title={`As versões vêm do event store (${status.eventLogDatabase}), que está em outro banco. A tabela payments fica em ${status.stateDatabase}.`}
    >
      Event store em outro banco <code>{status.eventLogDatabase}</code>
    </span>
  )
}
