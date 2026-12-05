import { request } from './client'
import type {
  AmendInput, AuditFilters, AuditTrail, CaptureResult, CommandResult, DeletedPayment, EventStoreStatus, Payment,
  PaymentComparison, PaymentHistory, PaymentInput, RawEvent,
} from './types'

/** Cliente tipado da API de pagamentos, vinculado ao usuário que executa as operações. */
export function createPaymentsApi(userId: string) {
  const get = <T>(path: string) => request<T>(path, { userId })
  const post = <T>(path: string, body: unknown) => request<T>(path, { method: 'POST', body, userId })
  const put = <T>(path: string, body: unknown) => request<T>(path, { method: 'PUT', body, userId })

  return {
    // Comandos (geram eventos)
    register: (customerId: string, input: PaymentInput) =>
      post<CommandResult>(`/customers/${customerId}/payments`, input),
    amend: (paymentId: string, input: AmendInput) =>
      put<CommandResult>(`/payments/${paymentId}`, input),
    remove: (paymentId: string, reason: string, expectedVersion: number | null) =>
      post<CommandResult>(`/payments/${paymentId}/delete`, { reason, expectedVersion }),
    restore: (paymentId: string, reason: string | null, expectedVersion: number | null) =>
      post<CommandResult>(`/payments/${paymentId}/restore`, { reason, expectedVersion }),

    // Consultas (derivadas dos eventos)
    deleted: (customerId: string) => get<DeletedPayment[]>(`/customers/${customerId}/payments/deleted`),
    list: (customerId: string, includeDeleted: boolean) =>
      get<Payment[]>(`/customers/${customerId}/payments?includeDeleted=${includeDeleted}`),
    get: (paymentId: string, version?: number) =>
      get<Payment>(`/payments/${paymentId}${version ? `?version=${version}` : ''}`),
    history: (paymentId: string) => get<PaymentHistory>(`/payments/${paymentId}/history`),
    compare: (paymentId: string, from: number, to: number) =>
      get<PaymentComparison>(`/payments/${paymentId}/compare?from=${from}&to=${to}`),
    events: (paymentId: string) => get<RawEvent[]>(`/payments/${paymentId}/events`),
    eventStoreStatus: () => get<EventStoreStatus>('/event-store/status'),
    audit: (customerId: string, filters: AuditFilters) => {
      const query = new URLSearchParams()
      // Datas do filtro são dias no fuso do usuário; a API recebe instantes (ISO com offset/UTC).
      if (filters.from) query.set('from', new Date(`${filters.from}T00:00:00`).toISOString())
      if (filters.to) query.set('to', new Date(`${filters.to}T23:59:59.999`).toISOString())
      if (filters.changeType) query.set('changeType', filters.changeType)
      return get<AuditTrail>(`/customers/${customerId}/payments/audit?${query}`)
    },

    // Legado: captura do que foi gravado direto na tabela payments
    reconcile: () => post<CaptureResult>('/admin/legacy/reconcile', {}),

    // Demo: SQL direto na tabela payments, sem evento (como um processo legado faria)
    legacy: {
      updateAmount: (paymentId: string, amount: number) =>
        post<void>(`/admin/legacy/simulate/payments/${paymentId}/amount`, { amount }),
      remove: (paymentId: string) => post<void>(`/admin/legacy/simulate/payments/${paymentId}/delete`, {}),
      insert: (customerId: string, amount: number, description: string) =>
        post<{ paymentId: string }>(`/admin/legacy/simulate/customers/${customerId}/payments`, { amount, description }),
    },
  }
}

export type PaymentsApi = ReturnType<typeof createPaymentsApi>
