-- Segundo banco no MESMO servidor, para a variante "event store em outro banco" rodar ao lado da variante padrão
-- sem uma interferir na outra. Mesma tabela legada e mesmos dados antigos de 01-legacy-payments.sql.
CREATE DATABASE IF NOT EXISTS payments_split DEFAULT CHARACTER SET utf8mb4;
GRANT ALL PRIVILEGES ON payments_split.* TO 'payments'@'%';

CREATE TABLE IF NOT EXISTS payments_split.payments (
  payment_id   CHAR(36)      NOT NULL PRIMARY KEY,
  customer_id  CHAR(36)      NOT NULL,
  amount       DECIMAL(18,2) NOT NULL,
  currency     CHAR(3)       NOT NULL,
  payment_date DATE          NOT NULL,
  method       VARCHAR(20)   NOT NULL,
  description  VARCHAR(250)  NULL,
  cost_center  VARCHAR(20)   NULL,
  INDEX ix_payments_customer (customer_id, payment_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

INSERT IGNORE INTO payments_split.payments (payment_id, customer_id, amount, currency, payment_date, method, description, cost_center) VALUES
  ('0b7e3c10-0000-4000-8000-000000000001', '22222222-2222-2222-2222-222222222222', 980.00,  'BRL', '2026-09-05', 'BankSlip',     'Aluguel setembro',   'CC-100'),
  ('0b7e3c10-0000-4000-8000-000000000002', '22222222-2222-2222-2222-222222222222', 980.00,  'BRL', '2026-10-05', 'BankSlip',     'Aluguel outubro',    'CC-100'),
  ('0b7e3c10-0000-4000-8000-000000000003', '22222222-2222-2222-2222-222222222222', 149.90,  'BRL', '2026-10-12', 'CreditCard',   'Plano de internet',  'CC-200'),
  ('0b7e3c10-0000-4000-8000-000000000004', '22222222-2222-2222-2222-222222222222', 2350.40, 'BRL', '2026-10-20', 'BankTransfer', 'Fornecedor ACME',    'CC-300');
