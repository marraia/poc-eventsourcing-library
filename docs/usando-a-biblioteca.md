# Como esta POC usa a `Marraia.EventSourcing`

Este documento mostra, com o código real da POC, como um sistema que **já tem uma tabela** passa a ter
histórico completo usando a biblioteca no modo **Histórico de eventos**, estilo B.
É o mesmo caminho para qualquer outra tabela, de qualquer domínio.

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
Em produção no Cloud SQL, a captura pode trocar para Google Datastream sem mudar os eventos.

## 8. O que fica no banco

| Tabela | De quem | Para quê |
|---|---|---|
| `payments` | do sistema (intocada) | estado atual |
| `es_events` | da biblioteca | os eventos: intenção, metadados e cópia da linha (append-only) |
| `es_streams` | da biblioteca | versão atual e impressão digital de cada linha (concorrência e detecção do legado) |
| `es_settings`, `es_schema_history` | da biblioteca | marcadores (carga inicial) e versão do schema |
| `es_outbox` | da biblioteca | eventos a caminho do event store em outro banco (só no modo outro banco) |
| `es_checkpoints`, `es_subject_keys` | da biblioteca | reservadas para projeções e LGPD (fases seguintes) |

Em produção, o schema vai por GMUD: `SchemaMode.Validate` na aplicação e o script de
`MySqlEventStoreSchema.GenerateScript()` anexado à mudança.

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

No Docker, as duas rodam lado a lado: **5174** (mesmo banco) e **5175** (outro banco). A etiqueta **Eventos:** no topo
da tela mostra qual é qual e, na 5175, quantos eventos estão na outbox. Na aba **Eventos brutos**, um evento ainda não
entregue aparece como **na outbox**.

Para ver a outbox em ação na 5175:

1. `docker stop eslib-eventstore`;
2. altere ou exclua um pagamento: grava normalmente, e a etiqueta mostra `N na outbox` em vermelho, com o erro;
3. `docker start eslib-eventstore`: em poucos segundos a outbox esvazia e o histórico volta completo.

## 10. Como experimentar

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
6. abra a **Auditoria do cliente**.

Para olhar os bancos: `localhost:13307` (bancos `payments` e `payments_split`, usuário `payments`, senha `payments`) e
`localhost:13308` (banco `eventstore`, usuário `eventstore`, senha `eventstore`).
