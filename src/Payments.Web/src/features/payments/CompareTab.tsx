import { useEffect, useState } from 'react'
import type { Payment, PaymentHistory } from '../../api/types'
import { EventLogLocationTag } from '../../app/EventStoreBadge'
import { useSession } from '../../app/session'
import { ErrorBox } from '../../components/Feedback'
import { FIELD_LABELS, formatFieldValue } from '../../lib/format'
import { useAsync } from '../../lib/useAsync'

const FIELDS: (keyof Payment)[] = ['amount', 'currency', 'paymentDate', 'method', 'description', 'isDeleted']

/** GET /payments/{id}/compare — diff entre duas versões quaisquer (não precisam ser vizinhas). */
export function CompareTab({ history }: { history: PaymentHistory }) {
  const { api } = useSession()
  const [from, setFrom] = useState(1)
  const [to, setTo] = useState(history.currentVersion)

  useEffect(() => {
    setFrom(1)
    setTo(history.currentVersion)
  }, [history.paymentId, history.currentVersion])

  const comparison = useAsync(() => api.compare(history.paymentId, from, to), [api, history.paymentId, from, to])
  const versions = history.entries.map((e) => e.version)
  const changed = new Set(comparison.data?.changes.map((c) => c.field))

  const versionSelect = (value: number, onChange: (v: number) => void, label: string) => (
    <label className="inline">
      {label}
      <select value={value} onChange={(e) => onChange(Number(e.target.value))}>
        {versions.map((v) => {
          const entry = history.entries[v - 1]
          return <option key={v} value={v}>v{v} · {entry?.changeType} · {entry?.performedBy}</option>
        })}
      </select>
    </label>
  )

  return (
    <>
      <EventLogLocationTag />
      <p className="tab-hint">
        Escolha duas versões. As diferenças se acumulam: comparar v1 com a atual mostra tudo o que mudou desde a inclusão.
      </p>
      <div className="compare-controls">
        {versionSelect(from, setFrom, 'De')}
        <button className="icon-button" title="Inverter" onClick={() => { setFrom(to); setTo(from) }}>⇄</button>
        {versionSelect(to, setTo, 'Para')}
      </div>

      {comparison.error && <ErrorBox error={comparison.error} />}
      {comparison.data && (
        <>
          <table className={`compare-table ${comparison.loading ? 'is-loading' : ''}`}>
            <thead>
              <tr><th>Campo</th><th>v{comparison.data.fromVersion}</th><th>v{comparison.data.toVersion}</th></tr>
            </thead>
            <tbody>
              {FIELDS.map((f) => (
                <tr key={f} className={changed.has(f) ? 'changed' : ''}>
                  <td>{FIELD_LABELS[f]}</td>
                  <td>{formatFieldValue(f, comparison.data!.from[f])}</td>
                  <td>{formatFieldValue(f, comparison.data!.to[f])}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p className="muted small">
            {changed.size === 0
              ? 'As duas versões são idênticas.'
              : `${changed.size} campo(s) diferente(s) entre v${comparison.data.fromVersion} e v${comparison.data.toVersion}.`}
          </p>
        </>
      )}
    </>
  )
}
