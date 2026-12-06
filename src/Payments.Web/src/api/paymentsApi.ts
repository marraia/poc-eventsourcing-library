import { request } from './client'
import type {
  AmendInput, AuditFilters, AuditTrail, CaptureResult, CommandResult, DeletedPayment, EventStoreStatus, Invoice,
  InvoiceCommandResult, InvoiceHistory, Order, OrderCommandResult, OrderHistory, Payment,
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

    // Faturas: segunda tabela no mesmo event store (id numérico gerado pelo AUTO_INCREMENT)
    invoices: {
      list: (customerId: string) => get<Invoice[]>(`/customers/${customerId}/invoices?includeDeleted=true`),
      history: (invoiceId: number) => get<InvoiceHistory>(`/invoices/${invoiceId}/history`),
      issue: (customerId: string, total: number, dueDate: string) =>
        post<InvoiceCommandResult>(`/customers/${customerId}/invoices`, { total, dueDate }),
      amend: (invoiceId: number, total: number, dueDate: string, reason: string | null, expectedVersion: number) =>
        put<InvoiceCommandResult>(`/invoices/${invoiceId}`, { total, dueDate, reason, expectedVersion }),
      action: (invoiceId: number, action: 'pay' | 'cancel' | 'delete' | 'restore', reason: string | null, expectedVersion: number) =>
        post<InvoiceCommandResult>(`/invoices/${invoiceId}/${action}`, { reason, expectedVersion }),
    },

    // Pedidos: modo Event Sourcing puro (sem tabela de estado; a lista vem da projeção orders_read)
    orders: {
      list: (customerId: string) => get<Order[]>(`/customers/${customerId}/orders?includeDeleted=true`),
      get: (orderId: string, version?: number) => get<Order>(`/orders/${orderId}${version ? `?version=${version}` : ''}`),
      history: (orderId: string) => get<OrderHistory>(`/orders/${orderId}/history`),
      place: (customerId: string, description: string) => post<OrderCommandResult>(`/customers/${customerId}/orders`, { description }),
      addItem: (orderId: string, sku: string, quantity: number, unitPrice: number, expectedVersion: number) =>
        post<OrderCommandResult>(`/orders/${orderId}/items`, { sku, quantity, unitPrice, expectedVersion }),
      removeItem: (orderId: string, sku: string, reason: string | null, expectedVersion: number) =>
        post<OrderCommandResult>(`/orders/${orderId}/items/remove`, { sku, reason, expectedVersion }),
      action: (orderId: string, action: 'ship' | 'cancel' | 'delete' | 'restore', reason: string | null, expectedVersion: number) =>
        post<OrderCommandResult>(`/orders/${orderId}/${action}`, { reason, expectedVersion }),
      rebuildProjection: () => post<{ rebuilt: number }>('/admin/projections/orders/rebuild', {}),
    },

    // Legado: captura do que foi gravado direto nas tabelas (payments e invoices)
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
