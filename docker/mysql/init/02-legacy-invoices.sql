-- Segunda tabela "que já existe", para mostrar mais de uma tabela no mesmo event store.
-- Diferente de payments: a chave é BIGINT AUTO_INCREMENT (o banco gera o id) e há uma coluna que o histórico
-- não acompanha (notes), preservada na restauração. DELETE físico, sem coluna de versão, como payments.

CREATE TABLE IF NOT EXISTS invoices (
  invoice_id   BIGINT        NOT NULL AUTO_INCREMENT PRIMARY KEY,
  customer_id  CHAR(36)      NOT NULL,
  number       VARCHAR(20)   NOT NULL,
  total        DECIMAL(18,2) NOT NULL,
  due_date     DATE          NOT NULL,
  status       VARCHAR(20)   NOT NULL,   -- Open, Paid, Cancelled
  notes        VARCHAR(250)  NULL,       -- só o legado usa: fora do histórico de campos, mas volta na restauração
  UNIQUE KEY ux_invoices_number (number),
  INDEX ix_invoices_customer (customer_id, due_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- Faturas "antigas", gravadas antes do event store (viram es-row-imported na carga inicial).
INSERT INTO invoices (customer_id, number, total, due_date, status, notes) VALUES
  ('22222222-2222-2222-2222-222222222222', 'NF-2026-0001', 980.00,  '2026-10-10', 'Paid', 'lote 7'),
  ('22222222-2222-2222-2222-222222222222', 'NF-2026-0002', 2350.40, '2026-11-10', 'Open', NULL);
