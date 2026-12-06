import type { ChangeType, EventSource, PaymentMethod } from '../api/types'

export const METHOD_LABELS: Record<PaymentMethod, string> = {
  Pix: 'Pix',
  CreditCard: 'Cartão de crédito',
  DebitCard: 'Cartão de débito',
  BankSlip: 'Boleto',
  BankTransfer: 'Transferência',
  Cash: 'Dinheiro',
}

export const CHANGE_LABELS: Record<ChangeType, string> = {
  Registered: 'Incluído',
  Amended: 'Alterado',
  Deleted: 'Excluído',
  Restored: 'Restaurado',
  Imported: 'Importado',
}

export const SOURCE_LABELS: Record<EventSource, string> = {
  api: 'pela API',
  import: 'carga inicial',
  legacy: 'fora do sistema',
}

export const FIELD_LABELS: Record<string, string> = {
  amount: 'Valor',
  currency: 'Moeda',
  paymentDate: 'Data do pagamento',
  method: 'Método',
  description: 'Descrição',
  isDeleted: 'Excluído',
  number: 'Número',
  total: 'Total',
  dueDate: 'Vencimento',
  status: 'Situação',
  itemCount: 'Quantidade de itens',
  items: 'Itens',
  orderId: 'Pedido',
  customerId: 'Cliente',
}

export const ORDER_STATUS_LABELS: Record<string, string> = { Open: 'Em aberto', Shipped: 'Enviado', Cancelled: 'Cancelado' }

export const INVOICE_STATUS_LABELS: Record<string, string> = { Open: 'Em aberto', Paid: 'Paga', Cancelled: 'Cancelada' }

export function formatMoney(amount: number, currency = 'BRL') {
  try {
    return new Intl.NumberFormat('pt-BR', { style: 'currency', currency }).format(amount)
  } catch {
    return `${currency} ${formatNumber(amount)}`
  }
}

export const formatNumber = (n: number) =>
  new Intl.NumberFormat('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 3 }).format(n)

/** "2026-11-05" → "05/11/2026", sem passar por Date (evita deslocamento de fuso). */
export function formatDate(isoDate: string) {
  const [y, m, d] = isoDate.split('-')
  return `${d}/${m}/${y}`
}

export const formatDateTime = (iso: string) =>
  new Date(iso).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'medium' })

/** Formata o valor de um campo do diff de acordo com o tipo do campo. */
export function formatFieldValue(field: string, value: unknown): string {
  if (value === null || value === undefined) return '—'
  switch (field) {
    case 'amount':
    case 'total': return formatNumber(Number(value))
    case 'dueDate': return formatDate(String(value))
    case 'status': return INVOICE_STATUS_LABELS[String(value)] ?? String(value)
    case 'paymentDate': return formatDate(String(value))
    case 'method': return METHOD_LABELS[value as PaymentMethod] ?? String(value)
    case 'isDeleted': return value ? 'sim' : 'não'
    default: return String(value)
  }
}

export const shortId = (id: string) => id.slice(-6)

export const todayIso = () => new Date().toISOString().slice(0, 10)
