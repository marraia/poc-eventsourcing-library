# Como esta POC usa a `Marraia.EventSourcing`

Este documento mostra, com o código real da POC, como um sistema que **já tem uma tabela** passa a ter
histórico completo usando a biblioteca no modo **Histórico de eventos**, estilo B.
É o mesmo caminho para qualquer outra tabela, de qualquer domínio.

> **Não conhece Event Sourcing?** Antes deste guia, leia os
> [Conceitos da biblioteca](https://github.com/marraia/marraia-eventsourcing/blob/main/docs/conceitos.md): o que é
> Event Sourcing, o que é o Histórico de eventos e a diferença entre os dois, com um exemplo do zero.

## 1. O ponto de partida

O sistema já existe e funciona assim:

- a tabela `payments` guarda o estado atual, **sem coluna de versão** e com **DELETE físico**;
- vários processos leem e gravam nessa tabela, inclusive **direto no banco** (o "legado");
- o acesso a dados usa **Dapper + `Marraia.MySql`**, com `IUnitOfWork` para as transações.

O que se quer: saber **tudo** o que aconteceu com cada pagamento (quem, quando, o quê, por quê), comparar versões,
ver e restaurar excluídos, **sem mudar a tabela e sem mudar o acesso a dados**.

## 2. O que muda no sistema

| Antes | Depois |
|---|---|
| Handler grava a tabela com o repositório Dapper | Igual, **mais uma linha**: `journal.RecordAsync(id, evento)` na mesma transação |
| Exclusão faz `DELETE` | Igual, com `RecordAsync` **antes** do `DELETE` |
| Não há histórico | Histórico, diff, viagem no tempo, auditoria e excluídos vêm do `IEventHistory` |
| Mudanças diretas no banco passam despercebidas | A biblioteca detecta e registra como "fora do sistema" |
| — | Tabelas novas `es_*` no mesmo banco (criadas por script, sem tocar em `payments`) |

**A tabela `payments` não muda nem uma coluna.**

## 3. Registro (Program / DependencyInjection)

```csharp
// 1. Acesso a dados como sempre
services.AddMySql(connectionString);                 // Marraia.MySql

// 2. Histórico de eventos da tabela payments
services.AddEventSourcing(es => es
    .UseMarraiaMySql()                               // usa a conexão e a transação do IUnitOfWork
    .UseAspNetCoreContext(o => o.PerformedByHeader = "X-User-Id")   // autor de cada evento
    .AddEventTypesFromAssemblyContaining<PaymentRegistered>()
    .ConfigureRelational(o => o.SchemaMode = SchemaMode.Auto)        // produção: Validate + script na GMUD
    .AddEventJournal<PaymentState, Guid>("payment", j => j
        .Table("payments", t => t
            .Key(x => x.PaymentId, "payment_id")
            .Column(x => x.CustomerId, "customer_id")
            .Column(x => x.Amount, "amount")
            .Column(x => x.Currency, "currency")
            .Column(x => x.PaymentDate, "payment_date")
            .Column(x => x.Method, "method")
            .Column(x => x.Description, "description"))
        .PartitionBy(x => x.CustomerId)               // auditoria e excluídos por cliente
        .DetectExternalChanges(TimeSpan.FromSeconds(10))
        .ImportBaselineOnStartup()));
```

- `PaymentState` é um `record` com as colunas que importam para o histórico. Colunas fora dele (como `cost_center`)
  não aparecem no diff, mas **são guardadas** na cópia da linha e voltam na restauração.
- `PartitionBy` diz como agrupar para consultas como "tudo do cliente X".
- Na subida, a biblioteca valida que a tabela e as colunas mapeadas existem, cria ou valida as tabelas `es_*`
  e faz a carga inicial das linhas que ainda não têm histórico.

## 4. Os eventos

```csharp
[EventType("payment-registered", Kind = ChangeKind.Created)]
public sealed record PaymentRegistered : IDomainEvent;

[EventType("payment-amended", Kind = ChangeKind.Amended)]
public sealed record PaymentAmended(string? Reason) : IDomainEvent, IHasReason;

[EventType("payment-deleted", Kind = ChangeKind.Deleted)]
public sealed record PaymentDeleted(string Reason) : IDomainEvent, IHasReason;

[EventType("payment-restored", Kind = ChangeKind.Restored)]
public sealed record PaymentRestored(string? Reason) : IDomainEvent, IHasReason;
```

- O nome em `[EventType]` é o que fica gravado: estável, nunca muda (renomear a classe não quebra nada).
- O evento **não repete os dados do pagamento**: a biblioteca lê a linha na mesma transação e guarda o estado depois da mudança.
  O evento carrega a **intenção** (o que aconteceu e por quê).
- `Kind` diz como o evento aparece no histórico. `IHasReason` faz o motivo aparecer na auditoria.

## 5. Os comandos

### Incluir

```csharp
using var transaction = unitOfWork.Begin();
await payments.InsertAsync(payment, ct);                                  // INSERT, como hoje
var version = await journal.RecordAsync(payment.PaymentId, new PaymentRegistered(), cancellationToken: ct);
transaction.Commit();
```

### Alterar

```csharp
var version = await journal.SyncAsync(id, ct);       // 1. registra antes o que o legado mudou (transação própria)

using var transaction = unitOfWork.Begin();
var current = await payments.GetAsync(id, ct) ?? throw new NotFoundException(...);
if (expectedVersion is { } v && v != version)        // 2. quem via versão antiga recebe 409
    throw new ConcurrencyException("payment", id.ToString(), v, version ?? 0);
PaymentRules.EnsureChanged(current.Details, requested);                  // 3. regra de negócio do sistema
await payments.UpdateAsync(id, requested, ct);                           //    UPDATE, como hoje
await journal.RecordAsync(id, new PaymentAmended(reason), version, ct);  //    evento na mesma transação
transaction.Commit();
```

### Excluir (DELETE físico)

```csharp
var version = await journal.SyncAsync(id, ct);
using var transaction = unitOfWork.Begin();
// ... validações ...
await journal.RecordAsync(id, new PaymentDeleted(reason), version, ct);  // ANTES do DELETE: guarda a cópia da linha
await payments.DeleteAsync(id, ct);                                      // DELETE, como hoje
transaction.Commit();
```

Se o `DELETE` vier antes do `RecordAsync`, a biblioteca recusa (`EventSourcingUsageException`): sem a linha,
não há como guardar a cópia para restaurar depois.

### Restaurar

```csharp
var version = await journal.SyncAsync(id, ct);
using var transaction = unitOfWork.Begin();
await journal.RestoreRowAsync(id, new PaymentRestored(reason), version, ct);   // recria a linha a partir da cópia
transaction.Commit();
```

A linha volta **idêntica**, inclusive colunas que o histórico não mostra (`cost_center`).

### As três regras para não perder histórico

1. **`RecordAsync` dentro da transação, antes do `Commit`.** Sem transação aberta, a biblioteca recusa.
2. **Na exclusão, `RecordAsync` antes do `DELETE`.**
3. **`SyncAsync` antes de abrir a transação**, para registrar o que o legado mudou mesmo se o comando falhar.

## 6. As consultas

| Pergunta | Fonte | Código |
|---|---|---|
| Qual o estado atual? | tabela `payments` (sempre atualizada) | repositório Dapper, como hoje |
| Qual a versão atual? | biblioteca | `journal.GetVersionsAsync(ids)` |
| O que aconteceu com este pagamento? | biblioteca | `history.GetAsync(id)` → `Entries` (quem, quando, motivo, de → para) |
| Como estava na versão N? | biblioteca | `history.GetAsync(id)` → `AtVersion(n)` |
| O que mudou entre as versões A e B? | biblioteca | `history.GetAsync(id)` → `Diff(a, b)` |
| Tudo o que o cliente fez | biblioteca | `history.GetByPartitionAsync(customerId)` |
| Quais pagamentos foram excluídos? | biblioteca | `history.GetDeletedAsync(customerId)` |

A POC converte o `EntityHistory<PaymentState>` da biblioteca para os contratos que a API já tinha
(`PaymentHistoryMapping`), por isso **o frontend não precisou mudar**.

## 7. O que o legado faz direto no banco

| O legado faz | A biblioteca registra | Quando |
|---|---|---|
| `UPDATE payments ...` | `es-row-changed-externally` | na próxima reconciliação (10s) ou no próximo comando sobre a linha (`SyncAsync`) |
| `INSERT INTO payments ...` | `es-row-registered-externally` | na próxima reconciliação |
| `DELETE FROM payments ...` | `es-row-deleted-externally` | na próxima reconciliação |

Esses eventos aparecem com origem `legacy` e autor `legacy-system`. Limitações (da reconciliação, não do desenho):
duas mudanças do legado no mesmo intervalo viram uma só; a hora é a da detecção; não há autor real nem motivo.
O Google Datastream **não** entra na biblioteca: se o negócio precisar de cada alteração física do legado com a hora
real, isso vem de um processo à parte (Cloud SQL → Datastream → BigQuery, com views de versões e exclusões), e a
reconciliação continua aqui. Nenhuma captura pelo binlog traz quem nem por quê. Decisão: [ADR-0006](https://github.com/marraia/marraia-eventsourcing/blob/main/docs/adr/0006-datastream-fora-da-biblioteca.md).

**Custo em tabelas grandes.** Cada ciclo verifica a tabela inteira e registra todas as mudanças no mesmo ciclo, lendo
em blocos pela chave e comparando no banco com índice. Só uma instância da API reconcilia cada tabela por vez, e as
tabelas (`payments`, `invoices`) rodam em paralelo. Referência medida no Docker Desktop: **1 milhão de linhas ≈ 14 s
por passada**; 12 mil mudanças do legado registradas em ≈ 1 minuto. Na POC o intervalo é 10 s porque as tabelas são
pequenas; em produção, use um intervalo bem maior que a duração da passada (ex.: 1 hora para tabelas de milhões de
linhas). Detalhes e medição: ADR-0005 da biblioteca.

## 7.1 Mais de uma tabela: as faturas

A POC tem uma **segunda tabela legada**, `invoices` (script `docker/mysql/init/02-legacy-invoices.sql`), para mostrar
como acrescentar tabelas ao mesmo event store. Ela é diferente de `payments` de propósito:

| | `payments` | `invoices` |
|---|---|---|
| Chave | `CHAR(36)` (GUID gerado pela aplicação) | `BIGINT AUTO_INCREMENT` (gerado pelo banco) |
| Tipo de estado (`TState`) | `PaymentState` | `InvoiceState` |
| Nome no event store (`stream_type`) | `payment` | `invoice` |
| Coluna fora do histórico, preservada na restauração | `cost_center` | `notes` |

**Registro:** um `AddEventJournal` por tabela, no mesmo `AddEventSourcing`
(`src/Payments.Infrastructure/DependencyInjection.cs`):

```csharp
.AddEventJournal<PaymentState, Guid>("payment", j => j.Table("payments", ...).PartitionBy(x => x.CustomerId))
.AddEventJournal<InvoiceState, long>("invoice", j => j                 // chave BIGINT AUTO_INCREMENT
    .Table("invoices", t => t
        .Key(x => x.InvoiceId, "invoice_id")
        .Column(x => x.CustomerId, "customer_id")
        .Column(x => x.Number, "number")
        .Column(x => x.Total, "total")
        .Column(x => x.DueDate, "due_date")
        .Column(x => x.Status, "status"))
    .PartitionBy(x => x.CustomerId))
```

**Chave AUTO_INCREMENT no comando:** o id só existe depois do `INSERT`. O repositório devolve o `LAST_INSERT_ID()` e o
handler registra o evento com ele, **na mesma transação** (`src/Payments.Application/Invoices/InvoiceCommands.cs`):

```csharp
using var transaction = unitOfWork.Begin();
var id = await invoices.InsertAsync(customerId, number, total, dueDate, ct);   // INSERT + LAST_INSERT_ID()
await journal.RecordAsync(id, new InvoiceIssued(), cancellationToken: ct);    // IEventJournal<InvoiceState, long>
transaction.Commit();
```

O resto é igual aos pagamentos: `SyncAsync` antes de alterar, evento antes do `DELETE`, `RestoreRowAsync` para recriar
a linha **com o mesmo id**, e `IEventHistory<InvoiceState, long>` para o histórico.

**No banco não aparece nenhuma tabela nova da biblioteca:** os eventos das faturas ficam nas mesmas `es_streams`,
`es_events` e `es_outbox`, separados pela coluna `stream_type`. Carga inicial, reconciliação do legado e entrega para o
outro banco valem para as duas tabelas.

**Regras:** nome (`stream_type`), tabela e tipo de estado não podem se repetir entre journals; a biblioteca recusa na
configuração. O nome fica gravado nos eventos: nunca mude depois de gravar.

**Na tela:** menu **Faturas** (emitir, alterar, pagar, cancelar, excluir, restaurar e histórico de cada fatura).

```sql
SELECT stream_type, COUNT(*) FROM es_events GROUP BY stream_type;   -- payment e invoice no mesmo event store
SELECT * FROM invoices;
```

## 7.2 Pedidos: o modo Event Sourcing puro

Pagamentos e faturas usam o modo **Histórico de eventos**, porque já existem numa tabela da qual outros processos
dependem. **Pedidos** são uma entidade **nova**, então usam o outro modo da biblioteca, o **Event Sourcing puro**: não
existe tabela `orders` com o estado. O pedido **é** a sequência dos seus eventos.

| | Pagamentos e faturas (Histórico de eventos) | Pedidos (Event Sourcing puro) |
|---|---|---|
| Registro | `AddEventJournal<PaymentState, Guid>(...)` | `AddEventSourced<Order, Guid>(...)` |
| Onde está o estado atual | na tabela `payments` / `invoices` | **nos eventos** (reconstruído a cada leitura) |
| Quem grava | o repositório do sistema + `RecordAsync` | o `IAggregateRepository` da biblioteca |
| Regras de negócio | nos handlers, como sempre | no agregado `Order` (`Raise` / `When`) |
| O evento guarda | intenção + cópia da linha | só o fato (item, preço, motivo) |
| Exclusão | DELETE físico + evento | só o evento `order-deleted` |
| Restaurar | `RestoreRowAsync` recria a linha | o evento `order-restored` |
| Mudanças feitas direto no banco | detectadas (reconciliação) | não existem: só a biblioteca grava |
| Lista por cliente | `SELECT` na tabela | projeção `orders_read` (reconstruível) |

**O agregado** (`src/Payments.Domain/Orders/Order.cs`): o comando valida e gera o evento; o `When` só aplica.

```csharp
public sealed class Order : AggregateRoot<Guid>, IHasState<OrderState>
{
    private Order() { }   // a biblioteca usa para reconstruir o pedido a partir dos eventos

    public void AddItem(string sku, int quantity, decimal unitPrice)
    {
        EnsureOpen("receber itens");                                   // regra
        Raise(new OrderItemAdded(sku, quantity, unitPrice));          // fato
    }

    protected override void When(IDomainEvent e)
    {
        switch (e)
        {
            case OrderPlaced x: Id = x.OrderId; CustomerId = x.CustomerId; Status = OrderStatus.Open; break;
            case OrderItemAdded x: _lines.Add(new OrderLine(x.Sku, x.Quantity, x.UnitPrice)); break;
            // ...
        }
    }

    public OrderState ToState() => ...;   // o que aparece no histórico e no diff
}
```

**Registro** (`src/Payments.Infrastructure/DependencyInjection.cs`), no mesmo `AddEventSourcing` dos journals:

```csharp
.AddEventSourced<Order, Guid>("order", s => s
    .PartitionBy(o => o.CustomerId)          // auditoria e excluídos por cliente
    .Project<OrdersReadProjection>())        // tabela orders_read, na mesma transação dos eventos
```

**Os comandos** (`src/Payments.Application/Orders/OrderUseCases.cs`): sem tabela, sem Unit of Work, sem `RecordAsync`.

```csharp
var order = Order.Place(Guid.CreateVersion7(), customerId, description);
await orders.CreateAsync(order, ct);                                               // evento order-placed, versão 1

await orders.UpdateAsync(orderId, o => o.AddItem(sku, qty, price), expectedVersion, ct);   // 409 se a versão mudou
```

O `UpdateAsync` faz tudo numa transação: trava o pedido em `es_streams`, lê os eventos, reconstrói o `Order`, confere
a versão, executa o método, grava os eventos novos e atualiza a projeção `orders_read`.

**A projeção** (`src/Payments.Infrastructure/Orders/OrdersReadProjection.cs`) grava a partir do estado do agregado
(upsert; `DELETE` quando o pedido está excluído). Por isso é idempotente e pode ser reconstruída:
`POST /admin/projections/orders/rebuild` (ou o link na tela) reescreve a tabela a partir dos eventos. A tabela é da
aplicação (script `docker/mysql/init/03-orders-read-model.sql`), não da biblioteca.

**Leitura:**

| Pergunta | De onde vem |
|---|---|
| pedidos do cliente | projeção `orders_read` (excluídos: `IEventHistory.GetDeletedAsync`) |
| o pedido agora | `orders.FindAsync(id)`: reaplica todos os eventos |
| o pedido na versão 3 | `orders.FindAtVersionAsync(id, 3)`: reaplica os eventos 1 a 3 |
| histórico, diff, auditoria | `IEventHistory<OrderState, Guid>`, o mesmo de pagamentos e faturas |

**No banco:** os eventos dos pedidos ficam nas mesmas `es_streams` e `es_events` (ou `es_outbox`), com
`stream_type = 'order'`. Em `es_streams` o pedido não tem impressão digital nem cópia de linha (não há linha).

**Com o histórico em outro banco (exemplo 2):** funciona igual, mas aqui **gravar e ler o pedido dependem do
`eventstore` estar no ar**, porque o estado vem dos eventos. Pagamentos e faturas continuam gravando sem ele.

**Na tela:** menu **Pedidos ES**: criar, adicionar e remover itens, enviar, cancelar, excluir, restaurar, o controle
"Estado na versão" (viagem no tempo reconstruída dos eventos) e o JSON de cada evento gravado.

```sql
SELECT version, event_type, performed_by, data FROM es_events WHERE stream_type = 'order' ORDER BY stream_id, version;
SELECT * FROM orders_read;   -- projeção: pode apagar e reconstruir
```

## 8. O que fica no banco

A biblioteca cria **só as tabelas que o papel de cada banco exige**; nenhuma fica vazia sem uso.

| Tabela | De quem | Para quê | Em qual banco |
|---|---|---|---|
| `payments`, `invoices` | do sistema (intocadas) | estado atual | banco principal |
| `orders_read` | do sistema | projeção dos pedidos (Event Sourcing): lista por cliente, reconstruível | banco principal |
| `es_streams` | da biblioteca | versão atual, impressão digital e cópia de cada linha (conflito de versão, detecção do legado, restauração de excluídos) | banco principal: é gravada **na mesma transação** de `payments` |
| `es_settings` | da biblioteca | marcadores internos (ex.: carga inicial concluída) | banco principal |
| `es_events` | da biblioteca | os eventos: intenção, metadados e cópia da linha (append-only) | no banco do histórico: o principal (exemplo 1) ou o `eventstore` (exemplo 2) |
| `es_outbox` | da biblioteca | eventos a caminho do outro banco | só no banco principal do **exemplo 2** |
| `es_schema_history` | da biblioteca | versão e partes do schema aplicadas naquele banco | em todo banco com tabelas `es_*` |

Em produção, o schema vai por GMUD: `SchemaMode.Validate` na aplicação e um script de
`MySqlEventStoreSchema.GenerateScript(...)` **para cada banco** anexado à mudança:

```csharp
// Exemplo 1: tudo no mesmo banco
MySqlEventStoreSchema.GenerateScript(0, SchemaParts.SameDatabase);      // es_streams, es_settings, es_events
// Exemplo 2: um script para cada banco
MySqlEventStoreSchema.GenerateScript(0, SchemaParts.StateDatabase);     // banco principal: es_streams, es_settings, es_outbox
MySqlEventStoreSchema.GenerateScript(0, SchemaParts.EventLogDatabase);  // eventstore: es_events
```

## 9. Event store no mesmo banco ou em outro banco

Onde os eventos ficam é **decisão de quem implementa**, por configuração. Os comandos (seção 5) e as consultas (seção 6)
são **os mesmos** nas duas opções.

```json
"EventStore": { "Mode": "SameDatabase" }          // padrão: es_events no banco da tabela payments
"EventStore": { "Mode": "SeparateDatabase" }      // es_events em outro banco (ConnectionStrings:EventStore)
```

```csharp
// Payments.Infrastructure/DependencyInjection.cs
if (eventStore.IsSeparate)
    es.UseSeparateMySqlEventLog(eventStore.EventLogConnectionString!);
```

| | Mesmo banco (padrão) | Outro banco |
|---|---|---|
| Na transação do comando | `payments` + `es_streams` + `es_events` | `payments` + `es_streams` + `es_outbox` |
| Os eventos chegam a `es_events` | na hora | em ~1 segundo (worker da biblioteca) |
| O que a tela vê logo após gravar | o evento | o evento (as consultas incluem a outbox) |
| Banco do histórico fora do ar | — | gravar continua funcionando; o histórico fica indisponível; nada se perde |
| Restaurar excluído | funciona | funciona (a cópia da linha fica em `es_streams`, no banco da tabela) |
| Quando escolher | a maioria dos sistemas | volume alto, ou para não pesar o banco principal |

No Docker, as duas rodam como **dois exemplos independentes, cada um com os seus bancos** (seção 10): **5174** (mesmo banco) e **5175** (outro banco). A etiqueta **Eventos:** no topo
da tela mostra qual é qual e, na 5175, quantos eventos estão na outbox. Na aba **Eventos brutos**, um evento ainda não
entregue aparece como **na outbox**.

Para ver a outbox em ação na 5175:

1. `docker stop es-outro-banco-eventstore`;
2. altere ou exclua um pagamento: grava normalmente, e a etiqueta mostra `N na outbox` em vermelho, com o erro;
3. `docker start es-outro-banco-eventstore`: em poucos segundos a outbox esvazia e o histórico volta completo.

## 10. Os dois exemplos e os bancos de cada um

O Docker sobe **dois exemplos independentes** da mesma aplicação. Cada um tem a **sua API, o seu frontend e os seus
bancos**; nada é compartilhado entre eles. O código é o mesmo: a única diferença é **onde o histórico (os eventos) é
guardado**, decidido por configuração (seção 9).

| | **Exemplo 1: histórico no mesmo banco** | **Exemplo 2: histórico em outro banco** |
|---|---|---|
| Frontend | http://localhost:5174 | http://localhost:5175 |
| API | http://localhost:5098/scalar | http://localhost:5099/scalar |
| Banco principal (a tabela `payments`) | `es-mesmo-banco-mysql`, porta 13307 | `es-outro-banco-mysql`, porta 13308 |
| Banco do histórico (`es_events`) | o mesmo banco principal | `es-outro-banco-eventstore`, porta 13309 |
| Configuração | `EventStore:Mode = SameDatabase` | `EventStore:Mode = SeparateDatabase` + `ConnectionStrings:EventStore` |

Nos dois exemplos o banco principal se chama `payments` e tem as mesmas tabelas `payments` (4 pagamentos iniciais) e
`invoices` (2 faturas iniciais): são as "suas tabelas de sempre". Para subir só um deles:

```bash
docker compose up -d --build mesmo-banco-web    # só o exemplo 1
docker compose up -d --build outro-banco-web    # só o exemplo 2
```

### Exemplo 1: tudo no mesmo banco

```
es-mesmo-banco-mysql (13307)
└── banco payments
    ├── payments           ← a tabela legada (estado atual)
    ├── orders_read        ← projeção dos pedidos (modo Event Sourcing): só para listar
    ├── es_streams         ← controle: versão atual e cópia de cada pagamento
    ├── es_events          ← o histórico: todos os eventos
    ├── es_settings        ← marcador: carga inicial já feita
    └── es_schema_history  ← versão do schema aplicada (partes: state, event-log)
```

Quando um pagamento é alterado, tudo acontece numa **única transação**:

1. a linha em `payments` é atualizada;
2. um evento novo entra em `es_events` (por exemplo: "PaymentAmended, v3, por maria, motivo X");
3. `es_streams` passa a dizer "esse pagamento está na versão 3".

Ou grava tudo, ou nada. O histórico nunca fica atrasado, e **uma conexão só mostra tudo**.

### Exemplo 2: histórico em outro banco

```
es-outro-banco-mysql (13308)                      es-outro-banco-eventstore (13309)
└── banco payments                                └── banco eventstore
    ├── payments           ← a tabela legada          ├── es_events          ← o histórico fica AQUI
    ├── orders_read        ← projeção dos pedidos     │
    ├── es_streams         ← controle de versões      └── es_schema_history  ← versão do schema (parte: event-log)
    ├── es_outbox          ← "caixa de saída" ──────────────▲ (~1 segundo depois)
    ├── es_settings        ← marcador: carga inicial já feita
    └── es_schema_history  ← versão do schema (partes: state, outbox)
```

**Por que o banco principal tem tabelas `es_*` mesmo com o histórico em outro banco?** Porque `es_streams` e
`es_outbox` são gravadas **na mesma transação** do `INSERT`/`UPDATE`/`DELETE` em `payments`. Se o evento fosse direto
para o outro servidor, não haveria uma transação única: uma falha no meio deixaria a tabela alterada sem histórico.
Note que **não existe `es_events` no banco principal** e que o `eventstore` só tem o histórico.

Quando um pagamento é alterado:

1. **Na transação do banco principal:** atualiza `payments`, atualiza `es_streams` e coloca o evento em `es_outbox`.
   Não existe transação entre dois servidores, por isso o evento fica primeiro nessa caixa de saída.
2. **Cerca de 1 segundo depois:** um processo em segundo plano da biblioteca (`OutboxDeliveryWorker`) pega os eventos
   da `es_outbox` em lotes de até 200, grava todos de uma vez em `es_events` no `eventstore` e, só depois disso,
   **apaga** essas linhas da outbox. Por isso a `es_outbox` normalmente aparece **vazia**: ela só guarda o que ainda
   está a caminho.

Se o `eventstore` cair, a aplicação continua gravando: os eventos se acumulam na `es_outbox` e são entregues quando ele
voltar. Nada se perde, nada se duplica (se uma entrega se repetir, o `eventstore` reconhece o evento pelo `event_id`).

**Vazão medida neste Docker:** cerca de **2.000 eventos por segundo** (20 mil eventos entregues em ~10 segundos).
Os detalhes (lotes, índice, por que apagar na entrega) estão no ADR-0002 da biblioteca.

### Onde olhar cada coisa

| Quero ver… | Exemplo 1 (13307) | Exemplo 2 |
|---|---|---|
| o pagamento como está hoje | `payments` | `payments` no banco principal (13308) |
| o histórico (eventos) | `es_events` | **`es_events` no `eventstore` (13309)** |
| em que versão cada pagamento está | `es_streams` | `es_streams` no banco principal (13308) |
| eventos a caminho do outro banco | não existe | `es_outbox` no banco principal (13308); vazia quando está tudo entregue |

### Strings de conexão

| Conexão | String de conexão (.NET) |
|---|---|
| Exemplo 1: tabela e histórico | `Server=localhost;Port=13307;Database=payments;User ID=payments;Password=payments` |
| Exemplo 2: banco principal (tabela, controle e outbox) | `Server=localhost;Port=13308;Database=payments;User ID=payments;Password=payments` |
| Exemplo 2: event store (histórico) | `Server=localhost;Port=13309;Database=eventstore;User ID=eventstore;Password=eventstore` |

No DBeaver ou em outra ferramenta JDBC, use `jdbc:mysql://localhost:13307/payments` (troque a porta e o banco conforme a
tabela acima) com as propriedades `allowPublicKeyRetrieval=true` e `useSSL=false`, que o MySQL 8 exige numa conexão
local sem SSL.

### Consultas úteis

No banco principal (13307 ou 13308):

```sql
SELECT * FROM payments;
SELECT stream_id, version, updated_at FROM es_streams;
SELECT id, stream_id, version, created_at, attempts, last_error
FROM es_outbox ORDER BY id;   -- só no exemplo 2: o que ainda não chegou ao eventstore
```

No banco do histórico (13307 no exemplo 1, 13309 no exemplo 2):

```sql
SELECT position, stream_id, version, event_type, source, performed_by, occurred_at, data
FROM es_events
ORDER BY position;
```

Para ver os dois lados no exemplo 2: inclua um pagamento na tela 5175 e consulte `payments` na porta 13308 (a linha
aparece na hora) e `es_events` na porta 13309 (o evento chega em cerca de 1 segundo). Para ver a outbox segurando
eventos, siga os passos do fim da seção 9.

### Rodando a API fora do Docker

Com os bancos no Docker, dá para rodar a API pelo `dotnet run` em qualquer um dos dois modos:

```bash
dotnet run --project src/Payments.Api --launch-profile http               # exemplo 1 (porta 5098)
dotnet run --project src/Payments.Api --launch-profile http-outro-banco   # exemplo 2 (porta 5099)
```

O perfil `http-outro-banco` só troca três configurações: `EventStore__Mode`, `ConnectionStrings__Payments` e
`ConnectionStrings__EventStore`.

## 11. Como experimentar

```bash
git clone --recurse-submodules https://github.com/marraia/poc-eventsourcing-library.git
cd poc-eventsourcing-library
docker compose up -d --build
```

Abra http://localhost:5174 (event store no mesmo banco) ou http://localhost:5175 (event store em outro banco) e:

1. veja os 4 pagamentos antigos com a etiqueta **importado** (carga inicial);
2. inclua e altere um pagamento, trocando o usuário em **Agindo como**;
3. use **Simular processo legado** para mudar o valor direto no banco e veja a mudança entrar no histórico como **fora do sistema**;
4. exclua (a linha some da tabela) e restaure (a linha volta igual);
5. abra as abas **Histórico**, **Viagem no tempo**, **Comparar versões** e **Eventos brutos**;
6. abra a **Auditoria do cliente**;
7. no menu **Pedidos ES**, veja o modo Event Sourcing puro: crie um pedido, adicione itens, mova o controle
   "Estado na versão" e compare com pagamentos e faturas (seção 7.2).

Para entender os dois exemplos e olhar os bancos de cada um, veja a seção 10.
