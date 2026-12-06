// Contratos da API (espelham os DTOs da camada Application).

export const PAYMENT_METHODS = ['Pix', 'CreditCard', 'DebitCard', 'BankSlip', 'BankTransfer', 'Cash'] as const
export type PaymentMethod = (typeof PAYMENT_METHODS)[number]

export const CHANGE_TYPES = ['Registered', 'Amended', 'Deleted', 'Restored', 'Imported'] as const
export type ChangeType = (typeof CHANGE_TYPES)[number]

/** Origem do evento: API, carga inicial ou processo legado (alterado direto na tabela payments). */
export type EventSource = 'api' | 'import' | 'legacy'

export interface Payment {
  paymentId: string
  customerId: string
  version: number
  amount: number
  currency: string
  paymentDate: string // yyyy-MM-dd
  method: PaymentMethod
  description: string | null
  isDeleted: boolean
}

export interface PaymentInput {
  amount: number
  currency: string
  paymentDate: string
  method: PaymentMethod
  description: string | null
}

export interface AmendInput extends PaymentInput {
  reason: string | null
  expectedVersion: number | null
}

export interface CommandResult {
  paymentId: string
  version: number
}

export interface FieldChange {
  field: string
  from: unknown
  to: unknown
}

export interface HistoryEntry {
  paymentId: string
  version: number
  changeType: ChangeType
  source: EventSource
  occurredAt: string
  performedBy: string
  reason: string | null
  changes: FieldChange[]
}

export interface PaymentHistory {
  paymentId: string
  customerId: string
  currentVersion: number
  isDeleted: boolean
  entries: HistoryEntry[]
}

export interface PaymentComparison {
  paymentId: string
  fromVersion: number
  toVersion: number
  from: Payment
  to: Payment
  changes: FieldChange[]
}

export interface AuditSummary {
  paymentsAffected: number
  registered: number
  amended: number
  deleted: number
  restored: number
  imported: number
  outsideSystem: number
}

export interface AuditTrail {
  customerId: string
  from: string | null
  to: string | null
  summary: AuditSummary
  entries: HistoryEntry[]
}

export interface AuditFilters {
  from?: string
  to?: string
  changeType?: ChangeType
}

export interface RawEvent {
  /** Posição no event store; 0 = ainda na outbox, a caminho do event store em outro banco. */
  position: number
  eventId: string
  streamId: string
  version: number
  eventType: string
  data: Record<string, unknown>
  metadata: { occurredAt: string; performedBy: string; correlationId: string; source: EventSource }
  /** Cópia da linha de payments depois da mudança (todas as colunas), guardada pela biblioteca. */
  rowImage: Record<string, string | null> | null
}

/** Excluído: a linha foi apagada da tabela payments; o estado vem do event store. */
export interface DeletedPayment {
  payment: Payment
  deletedAt: string
  deletedBy: string
  reason: string | null
  source: EventSource
}

export interface CaptureResult {
  inspected: number
  recorded: number
  failed: number
}

/** GET /event-store/status — onde estão os eventos e quantos ainda estão na outbox. */
export interface EventStoreStatus {
  mode: 'same-database' | 'separate-database'
  stateDatabase: string
  eventLogDatabase: string
  pendingInOutbox: number
  oldestPendingAt: string | null
  lastError: string | null
}

// ---- Faturas: segunda tabela no mesmo event store (chave BIGINT AUTO_INCREMENT)
export type InvoiceStatus = 'Open' | 'Paid' | 'Cancelled'

export interface Invoice {
  invoiceId: number
  customerId: string
  number: string
  total: number
  dueDate: string
  status: InvoiceStatus
  version: number
  isDeleted: boolean
}

export interface InvoiceHistoryEntry {
  invoiceId: number
  version: number
  changeType: ChangeType
  source: EventSource
  occurredAt: string
  performedBy: string
  reason: string | null
  eventType: string
  changes: FieldChange[]
}

export interface InvoiceHistory {
  invoiceId: number
  current: Invoice
  entries: InvoiceHistoryEntry[]
}

export interface InvoiceCommandResult {
  invoiceId: number
  version: number
}

// ---- Pedidos: modo Event Sourcing puro (o estado vem dos eventos; orders_read é uma projeção)
export type OrderStatus = 'Open' | 'Shipped' | 'Cancelled'

export interface OrderLine {
  sku: string
  quantity: number
  unitPrice: number
  total: number
}

export interface Order {
  orderId: string
  customerId: string
  description: string
  status: OrderStatus
  itemCount: number
  total: number
  version: number
  isDeleted: boolean
  lines: OrderLine[] | null
}

export interface OrderHistoryEntry {
  version: number
  changeType: ChangeType
  source: EventSource
  occurredAt: string
  performedBy: string
  reason: string | null
  eventType: string
  changes: FieldChange[]
  data: string
}

export interface OrderHistory {
  orderId: string
  current: Order
  entries: OrderHistoryEntry[]
}

export interface OrderCommandResult {
  orderId: string
  version: number
}
