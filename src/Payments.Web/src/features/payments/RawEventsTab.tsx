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
        Marraia.EventSourcing), gravadas na mesma transação que atualiza a tabela <code>payments</code>. O evento
        guarda a intenção (<code>data</code>) e a cópia da linha depois da mudança (<code>rowImage</code>). Tudo nas
        outras abas é derivado daqui.
      </p>
      {events.data.map((e) => (
        <details key={e.eventId} className="raw-event" open={e.version === events.data!.length}>
          <summary>
            <span className="version">v{e.version}</span>
            <code>{e.eventType}</code>
            <span className="muted small">{e.metadata.performedBy} · {e.metadata.source} · {formatDateTime(e.metadata.occurredAt)}</span>
          </summary>
          <pre>{JSON.stringify({ data: e.data, metadata: e.metadata, rowImage: e.rowImage, eventId: e.eventId }, null, 2)}</pre>
        </details>
      ))}
    </>
  )
}
