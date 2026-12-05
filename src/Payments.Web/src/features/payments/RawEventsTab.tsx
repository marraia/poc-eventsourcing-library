import { useSession } from '../../app/session'
import { ErrorBox, Loading } from '../../components/Feedback'
import { formatDateTime } from '../../lib/format'
import { useAsync } from '../../lib/useAsync'

/** GET /payments/{id}/events — o que de fato está gravado no event store. */
export function RawEventsTab({ paymentId, version }: { paymentId: string; version: number }) {
  const { api } = useSession()
  const events = useAsync(() => api.events(paymentId), [api, paymentId, version])

  if (events.error) return <ErrorBox error={events.error} />
  if (!events.data) return <Loading />

  return (
    <>
      <p className="tab-hint">
        Esta é a fonte da verdade do histórico: linhas imutáveis da tabela <code>es_events</code> (da biblioteca
        Marraia.EventSourcing). Com o event store no mesmo banco, elas são gravadas na mesma transação que atualiza a
        tabela <code>payments</code>; com o event store em outro banco, o evento entra na outbox nessa transação e chega
        ao outro banco em segundos (enquanto isso aparece como <span className="badge badge-amended">na outbox</span>).
        O evento guarda a intenção (<code>data</code>) e a cópia da linha depois da mudança (<code>rowImage</code>).
        Tudo nas outras abas é derivado daqui.
      </p>
      {events.data.map((e) => (
        <details key={e.eventId} className="raw-event" open={e.version === events.data!.length}>
          <summary>
            <span className="version">v{e.version}</span>
            <code>{e.eventType}</code>
            <span className="muted small">{e.metadata.performedBy} · {e.metadata.source} · {formatDateTime(e.metadata.occurredAt)}</span>
            {e.position === 0
              ? <span className="badge badge-amended" title="Gravado na outbox do banco da tabela; ainda não chegou ao event store">na outbox</span>
              : <span className="muted small" title="Posição global no event store">#{e.position}</span>}
          </summary>
          <pre>{JSON.stringify({ data: e.data, metadata: e.metadata, rowImage: e.rowImage, eventId: e.eventId, position: e.position }, null, 2)}</pre>
        </details>
      ))}
    </>
  )
}
