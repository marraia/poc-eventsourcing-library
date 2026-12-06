-- Pedidos: entidade NOVA, no modo Event Sourcing puro. Não existe tabela "orders" com o estado: o pedido é
-- reconstruído a partir dos eventos (es_events, stream_type = 'order').
-- Esta tabela é só uma PROJEÇÃO para listar pedidos por cliente: atualizada pela biblioteca na mesma transação dos
-- eventos e reconstruível a qualquer momento (POST /admin/projections/orders/rebuild). Pode ser apagada sem perder nada.

CREATE TABLE IF NOT EXISTS orders_read (
  order_id     CHAR(36)      NOT NULL PRIMARY KEY,
  customer_id  CHAR(36)      NOT NULL,
  description  VARCHAR(200)  NOT NULL,
  status       VARCHAR(20)   NOT NULL,   -- Open, Shipped, Cancelled
  item_count   INT           NOT NULL,
  total        DECIMAL(18,2) NOT NULL,
  version      BIGINT        NOT NULL,   -- versão do pedido no event store
  updated_at   DATETIME(6)   NOT NULL,
  INDEX ix_orders_read_customer (customer_id, updated_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
