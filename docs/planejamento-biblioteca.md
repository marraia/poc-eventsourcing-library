# Planejamento: biblioteca `Marraia.EventSourcing` (.NET)

> Documento de planejamento, elaborado com o agente arquiteto (`dotnet-eventsourcing-architect`). **Nada foi implementado
> ainda.** A base é esta POC, que vira o *sample* da biblioteca: branch `feature/mysql-read-model` (MySQL) e `main` (MongoDB).

---

## 1. Visão e escopo

Biblioteca .NET **genérica** de event sourcing (qualquer domínio; pagamentos é só o sample), fácil de injetar via DI,
com **dois modos de primeira classe sobre o mesmo núcleo**:

| | **Modo "tabela existente"** | **Modo "do zero"** (event sourcing puro) |
|---|---|---|
| Quando usar | a entidade já vive numa tabela de estado que outros processos leem e escrevem | entidade ou sistema novo, sem tabela legada |
| Fonte da verdade | a tabela é a verdade **operacional**; os eventos, a verdade do **histórico** | os eventos são a única verdade; o estado é derivado |
| Estado atual | a tabela existente, **sem mudar a estrutura** (DELETE físico ou lógico), atualizada na mesma transação dos eventos | projeções inline (mesma transação), assíncronas (com checkpoint) ou nenhuma (replay) |
| Mudanças externas | detectadas (`row_hash`), sincronizadas antes de cada comando, reconciliadas periodicamente | não existem |

**Núcleo comum:** agregado `Raise`/`When`, event store com concorrência otimista, nomes de evento estáveis e
`schema_version`, metadados automáticos, repositório genérico, histórico/diff/viagem no tempo/auditoria prontos,
motor de projeções e outbox.

**Regra de ouro do modo tabela existente:** a biblioteca **nunca sobrescreve** uma alteração feita fora dela.
Ela registra a alteração como evento e só então decide sobre o estado real.

**Fora de escopo:** message bus completo (sagas, scheduling), event store como servidor separado, snapshots antes de
medir a necessidade, multi-tenancy avançado na v1.

**Graduação:** quando o processo legado de uma entidade for desligado, ela passa do modo tabela existente para o modo
do zero **sem migrar eventos** (seção 2.3).

---

## 2. Os dois modos

### 2.1 Convivendo no mesmo sistema

```csharp
builder.Services.AddEventSourcing(es => es
    .UseMySql(builder.Configuration.GetConnectionString("Main")!)
    .AddEventTypesFromAssemblyContaining<PaymentRegistered>()

    // Modo "tabela existente": tabela payments intocada, eventos ao lado
    .AddStream<Payment, Guid>("payment", s => s
        .PartitionBy(p => p.CustomerId)
        .StateTable<PaymentState>("payments", t => t
            .Key(x => x.PaymentId, "payment_id")
            .Column(x => x.CustomerId, "customer_id", updatable: false)
            .Column(x => x.Amount, "amount")
            .Column(x => x.Method, "method", ColumnConverter.EnumAsString)
            .Column(x => x.Description, "description")
            .OnDelete(DeleteMode.Physical))                // ou .Logical("deleted_at", "deleted_by")
        .Project<CustomerBalanceProjection>())             // projeções extras também são permitidas

    // Modo "do zero": sem tabela legada
    .AddStream<Invoice, Guid>("invoice", s => s
        .PartitionBy(i => i.CustomerId)
        .EventSourcedOnly()
        .ProjectState<InvoiceState>("invoice_state")        // tabela de estado CRIADA e GERIDA pela lib
        .Project<InvoiceSummaryProjection>()                // inline customizada (mesma transação)
        .ProjectAsync<RevenueByDayProjection>())            // assíncrona com checkpoint (v1)

    .AddStream<AuditNote, Guid>("audit-note", s => s.EventSourcedOnly())   // sem projeção: só replay

    .AddExternalChangeCapture(c => c.Reconciliation(every: TimeSpan.FromMinutes(5))));
```

`StateTable` e `ProjectState` são **duas projeções inline embutidas no mesmo motor**. A diferença é quem é dono da tabela:

| | `StateTable` (tabela existente) | `ProjectState` (do zero) |
|---|---|---|
| Dono da tabela | o sistema legado | a biblioteca |
| DDL | **nunca** emitido pela lib; só validado | gerado a partir do mapeamento (script para GMUD, ou `Auto` em dev) |
| Colunas não mapeadas | preservadas; `row_image` guarda a linha inteira | não existem |
| Detecção de mudança externa | sim (`row_hash`) | não |
| Rebuild | **proibido** (é a verdade operacional) | permitido (replay em tabela nova + troca de nome) |

### 2.2 O que é obrigatório em cada modo

| Requisito | Tabela existente | Do zero |
|---|---|---|
| `AggregateRoot<TId>` + eventos com `[EventType]` | obrigatório | obrigatório |
| `IHasState<TState>` no agregado | **obrigatório** (tabela, hash, histórico) | opcional; necessário para `ProjectState`, diff e viagem no tempo |
| Mapeamento da tabela (chave, colunas, delete mode) | **obrigatório** | — |
| `ITrackExternalChanges<TState>` | **obrigatório**, salvo `.TrustNoExternalWriters()` | — |
| `row_image` | **sempre ligado** (restaurar após DELETE físico) | — |
| Sincronização antes do comando | ligada, não desligável com detecção ativa | — |
| Reconciliação periódica | ligada por padrão | — |
| Carga inicial (baseline import) | **obrigatória antes do go-live** (startup checa o marcador) | — |
| Validação da tabela no startup | **sim** | sim, para tabelas `ProjectState` |
| Chave da tabela | GUID com índice único **ou** `AUTO_INCREMENT` (MVP, seção 13.1) | GUID |

**Validações do modo tabela existente no startup** (somente leitura, via `INFORMATION_SCHEMA`):
- colunas mapeadas existem e têm tipos compatíveis;
- a chave é PK ou índice único;
- **colunas não mapeadas `NOT NULL` sem default derrubam o startup**, salvo `.DefaultFor("col", valor)` (senão o INSERT da API quebraria);
- permissões (warning): SELECT/INSERT/UPDATE/DELETE na tabela e **apenas** INSERT/SELECT em `es_events`.

### 2.3 Graduação

```csharp
.AddStream<Payment, Guid>("payment", s => s
    .StateTable<PaymentState>("payments", t => { /* mesmo mapeamento */ })
    .TrustNoExternalWriters())   // legado desligado: sem hash, sem reconciliação
```

Eventos, histórico e auditoria continuam os mesmos. Mais tarde a tabela pode virar `ProjectState` (rebuildável).

---

## 3. Avaliação vs. alternativas

| Critério | Marten | KurrentDB | Eventuous | NEventStore / SqlStreamStore | **Marraia.EventSourcing** |
|---|---|---|---|---|---|
| Banco | Postgres | servidor próprio | KurrentDB, Postgres, SQL Server (verificar versão atual) | vários / arquivado | **MySQL**, Postgres, Mongo |
| Modo do zero | excelente | excelente | bom | fraco | bom (escopo menor) |
| Projeção inline na mesma transação | sim | não | parcial | não | sim |
| Projeções assíncronas, daemon, rebuild | excelente | subscriptions nativas | bom | não | v1: daemon simples com checkpoint e rebuild |
| Tabela existente intocada + hash + reconciliação | não | não | não | não | **sim** |
| Histórico, diff, viagem no tempo, auditoria prontos | parcial | não | não | não | **sim, nos dois modos** |
| Mesmo modelo para legado e novo | — | — | — | — | **sim, com graduação** |
| Maturidade e comunidade | alta | alta | média | baixa | nenhuma (risco nosso) |

**Recomendações:**
- **Tabela existente:** não há alternativa pronta. Construir.
- **Do zero em MySQL (Cloud SQL):** usar a lib; os concorrentes não suportam MySQL.
- **Do zero em Postgres com projeções assíncronas pesadas** (muitos milhares de eventos/s, sharding): **usar Marten**.
- **Do zero em Postgres com volume moderado**, num time que já usa a lib: usar a lib pela padronização (decisão consciente).
- **KurrentDB:** só se quiserem operar mais um banco; não há transação com o banco relacional do sistema.

---

## 4. Pacotes e repositório

**Novo repositório** `marraia-eventsourcing`:

```
src/      Marraia.EventSourcing.*            (schema SQL embutido como resource nos providers)
tests/    Unit, Contract.MySql, Contract.PostgreSql, Contract.MongoDb, Compatibility
samples/  Payments  (a POC: Payment no modo tabela existente + uma entidade nova no modo do zero)
docs/     adr/, guias por modo
```

**Namespace `Marraia.EventSourcing.*`** (e não `Marraia.MySql`, que sugere "driver de MySQL" e pode colidir com pacotes
existentes). Reservar o prefixo `Marraia.*` no NuGet.org.

| Pacote | Conteúdo | Depende de |
|---|---|---|
| `Marraia.EventSourcing.Abstractions` | `AggregateRoot<TId>`, `IDomainEvent`, `[EventType]`, `IHasState<T>`, `IHasReason`, `ITrackExternalChanges<T>`, `IEventStore`, `IAggregateRepository<T,TId>`, `ExpectedVersion`, exceções | nada (o Domain referencia só este) |
| `Marraia.EventSourcing` (Core) | DI, registro de tipos, serializer (STJ congelado), upcasting, repositório, metadados, **history/diff/audit**, **motor de projeções**, contratos de outbox | Abstractions, `Microsoft.Extensions.*.Abstractions` |
| `Marraia.EventSourcing.Relational` | ADO.NET, gerador de SQL por dialeto, `StateTable`, `ProjectState`, `row_image`, hash, reconciliação, baseline, daemon assíncrono, outbox relacional, scripts de schema | Core |
| `Marraia.EventSourcing.MySql` | dialeto MySQL + scripts | Relational, MySqlConnector |
| `Marraia.EventSourcing.PostgreSql` | dialeto Postgres + scripts | Relational, Npgsql |
| `Marraia.EventSourcing.MongoDb` | store, projeções de coleção, change streams | Core, MongoDB.Driver 3.x |
| `Marraia.EventSourcing.AspNetCore` | metadados via `HttpContext`/`Activity`, conflito → 409 ProblemDetails, `MapHistoryEndpoints<T>()` | Core |
| `Marraia.EventSourcing.RabbitMq` | publisher do outbox | Core, RabbitMQ.Client 7 |
| `Marraia.EventSourcing.GooglePubSub` | publisher do outbox (v2) | Core, Google.Cloud.PubSub.V1 |
| `Marraia.EventSourcing.Testing` | Given/When/Then, store em memória, `FakeTimeProvider`, suíte de contrato reutilizável | Core |

**Engenharia:**
- target `net10.0` (LTS até nov/2028);
- **ADO.NET puro, sem Dapper** (menos dependências transitivas no consumidor);
- SemVer **lockstep** para todos os pacotes, versão por tag (MinVer);
- `EnablePackageValidation` + `PublicApiAnalyzers`, SourceLink, build determinístico, Central Package Management;
- CI no GitHub Actions: em todo PR, build + unit + contrato com Testcontainers (MySQL 8.0 como o Cloud SQL, Postgres 16/17,
  Mongo em replica set) + compatibilidade; em tag `v*`, pack e publish (NuGet.org com Trusted Publishing se público,
  GitHub Packages se privado);
- licença MIT se público, depois de confirmar a propriedade intelectual.

---

## 5. API pública

### 5.1 Eventos: atributo no record, validação no startup

```csharp
[EventType("payment-amended", Version = 2, Kind = ChangeKind.Amended)]
public sealed record PaymentAmended(Guid PaymentId, PaymentDetails Details, string Reason)
    : IDomainEvent, IHasReason;
```

- nomes em kebab-case, imutáveis e únicos; `Version` só cresce;
- o startup falha com tipo sem atributo, nome duplicado ou upcaster faltando entre versões;
- **atributo para nomes de evento, fluent para infraestrutura** (tabelas, projeções, upcasters);
- v2: source generator monta o registro em compile-time (sem reflexão).

### 5.2 Agregado

```csharp
public sealed class Invoice : AggregateRoot<Guid>, IHasState<InvoiceState>
{
    public void Issue(Guid customerId, Money total) { /* invariantes */ Raise(new InvoiceIssued(Id, customerId, total)); }
    protected override void When(IDomainEvent e) { switch (e) { case InvoiceIssued x: /* muta */ break; } }
    public InvoiceState ToState() => new(Id, CustomerId, Total, Status);
}
```

- `When` só muta estado; a decisão fica no método de comando;
- nada de `DateTime.Now`/`Guid.NewGuid()` no agregado (tempo vem do `TimeProvider`, ids do comando);
- **`TState`** (record imutável) é o único contrato de estado: alimenta `StateTable`, `ProjectState`, hash, histórico,
  diff e viagem no tempo (generaliza o `PaymentSnapshot` da POC);
- no modo tabela existente o agregado implementa `ITrackExternalChanges<TState>`: `RecordExternalChange(TState)`,
  `RecordExternalDeletion()`, `static RegisterFromOutside(TState)`, `static Import(TState)`. **Os eventos dessas
  mudanças são do domínio** (ex.: `PaymentChangedOutsideApi`); a lib não define um `RowChanged<T>` genérico.

### 5.3 Repositório (igual nos dois modos)

```csharp
public sealed class AmendPaymentHandler(IAggregateRepository<Payment, Guid> payments)
{
    public Task Handle(AmendPayment cmd, CancellationToken ct) =>
        payments.UpdateAsync(cmd.PaymentId, p => p.Amend(cmd.Details, cmd.Reason),
                             ExpectedVersion.Exact(cmd.ExpectedVersion), ct);
}
// também: CreateAsync, GetAsync, GetAtVersionAsync, SaveAsync
```

O que `UpdateAsync` faz **numa única transação**:

| Etapa | Tabela existente | Do zero |
|---|---|---|
| 1. Lock do stream (`es_streams FOR UPDATE`) | sim | sim |
| 2. Lock da linha da tabela + sincronização com o legado | sim | — |
| 3. Checagem de `expected version` | sim | sim |
| 4. Checagem de `row_hash` | sim | — |
| 5. Comando no agregado | sim | sim |
| 6. StateTable (INSERT, UPDATE das colunas mapeadas, DELETE, restore via `row_image`) | sim | — |
| 7. Projeções inline (`ProjectState` + customizadas) | sim | sim |
| 8. Append dos eventos | sim | sim |
| 9. Outbox | sim | sim |
| 10. Commit | sim | sim |

Ordem de locks fixa (stream → linha). Falha em qualquer etapa desfaz tudo. `IEventStore.AppendAsync` (baixo nível,
para import e migração) **não roda projeções**.

### 5.4 Metadados automáticos

`IEventMetadataProvider` (scoped): `PerformedBy` (`ClaimsPrincipal`), `CorrelationId`/`CausationId` (`Activity`/header),
`Source` (`api`, `import`, `legacy` ou custom), `Headers` livres. `OccurredAt` vem do `TimeProvider`. O pacote AspNetCore
registra a implementação padrão; em workers, `using (metadata.BeginScope(performedBy: "job-x"))`.

### 5.5 Histórico, diff, viagem no tempo, auditoria

```csharp
var h = await history.GetAsync<Payment, Guid, PaymentState>(id, ct);
h.Entries;          // versão, ChangeKind, origem, quando, quem, motivo, FieldChange[]
h.AtVersion(3);     // TState
h.Diff(2, 5);       // FieldChange[]
await audit.ByPartitionAsync<Payment>(customerId, from, to, ct);
await audit.DeletedAsync<Payment>(customerId, ct);
```

- funciona nos dois modos (sem `IHasState`, lista os eventos sem diff de campos);
- diff na v1 por reflexão em cache sobre `TState` (value objects achatados: `details.amount`), com `[AuditName]` e
  `[AuditIgnore]`; o nome do campo vem do atributo ou da coluna mapeada, não do nome C#;
- v2: source generator do comparer em compile-time;
- `ChangeKind` vem do atributo do evento; o motivo, de `IHasReason`.

### 5.6 Projeções

```csharp
// Inline: mesma transação do append (MVP)
public sealed class InvoiceSummaryProjection : IRelationalInlineProjection<Invoice>
{
    public Task ApplyAsync(RelationalProjectionContext ctx, Invoice invoice,
                           IReadOnlyList<StoredEvent> events, CancellationToken ct) => /* ctx.Connection, ctx.Transaction */;
}

// Assíncrona: lê o log de eventos com checkpoint, de vários streams (v1)
public sealed class RevenueByDayProjection : IRelationalAsyncProjection
{
    public IReadOnlyCollection<Type> Handles => [typeof(InvoiceIssued), typeof(InvoiceCancelled)];
    public Task ApplyAsync(RelationalProjectionContext ctx, IReadOnlyList<StoredEvent> batch, CancellationToken ct) => /* ... */;
}
```

| | Inline | Assíncrona |
|---|---|---|
| Consistência | imediata (read-your-writes) | eventual |
| Custo | aumenta a latência do comando | isolado num worker |
| Escopo | um stream por vez | qualquer conjunto de streams e tipos |
| Checkpoint | não precisa | `es_checkpoints`, gravado na mesma transação da projeção quando no mesmo banco; senão at-least-once com idempotência por `(stream_id, version)` |
| Rebuild | `ProjectState`: sim; customizada: se idempotente | sim (`IProjectionAdmin.RebuildAsync`) |
| Fase | **MVP** | **v1** |

Interfaces por família (`IRelational*`, `IMongo*`): sem fingir portabilidade. **Projeção nunca valida invariante** no comando.

---

## 6. Providers e schema

### 6.1 Contrato do store

```csharp
public interface IEventStore
{
    Task<AppendResult> AppendAsync(StreamId stream, ExpectedVersion expected, IReadOnlyList<EventData> events, CancellationToken ct);
    IAsyncEnumerable<StoredEvent> ReadStreamAsync(StreamId stream, long fromVersion = 0, CancellationToken ct = default);
    IAsyncEnumerable<StoredEvent> ReadByPartitionAsync(string streamType, string partitionKey, CancellationToken ct = default);
    IAsyncEnumerable<StoredEvent> ReadAllAsync(long fromPosition, long toPosition, int batchSize, CancellationToken ct = default);
}
```

- `StreamId` = `(stream_type, string id)`, com conversores para Guid, int, long e string;
- `version` int64, começa em 1, sem buracos; `event_id` único (idempotência), pode vir do chamador;
- concorrência: `UPDATE es_streams ... WHERE version = @expected` + índice único `(stream_type, stream_id, version)`;
  `ConcurrencyException` (e `ExternalChangeException` no modo tabela existente).

### 6.2 Schema relacional

| Tabela | Conteúdo |
|---|---|
| `es_events` | `position`, `event_id`, `stream_type`, `stream_id`, `version`, `partition_key`, `event_type`, `schema_version`, `data`, `metadata`, `row_image` (null no modo do zero), `occurred_at` DATETIME(6) UTC, `performed_by`, `correlation_id`, `causation_id`, `source` |
| `es_streams` | `stream_type`, `stream_id`, `partition_key`, `version`, `status`, `row_hash` + `hash_version` (null no modo do zero), timestamps |
| `es_checkpoints` | projeção, posição, timestamp (v1) |
| `es_outbox` | seção 8 (v1) |
| `es_settings` | marcadores (baseline concluído etc.) |
| `es_schema_history` | versões de schema aplicadas |

- tabelas **compartilhadas** com `stream_type` por padrão; **override por stream** (`.Tables("payment_events", "payment_streams")`)
  preserva os dados da POC;
- **schema SQL versionado é a fonte única** (scripts `NNN_*.sql` embutidos); tabelas `ProjectState` têm DDL gerado do mapeamento;
- modos: `Validate` (padrão, startup falha se faltar algo), `Auto` (dev/testes), `None`;
  `EventStoreSchema.GenerateScript(from)` gera o SQL para a GMUD.

### 6.3 Serialização (opções congeladas)

- System.Text.Json com opções fixas: camelCase, campos desconhecidos ignorados, ausente = `null`;
- **`decimal`**: número JSON sem expoente, preservando escala (`10.50`); leitura aceita número ou string, sem perda.
  MySQL: `LONGTEXT` + `CHECK (JSON_VALID)` (o tipo `JSON` normaliza decimais); Postgres: `jsonb`; Mongo (v2): string JSON;
- `DateOnly` como `yyyy-MM-dd`; instantes RFC 3339 UTC truncados em microssegundos; sessão MySQL em `time_zone = '+00:00'`;
- enums como string declarada (`[JsonStringEnumMemberName]`), não o nome C# implícito;
- upcasting: `IEventUpcaster` sobre `JsonNode`, encadeado por `(event_type, schema_version)` na leitura. **O evento gravado nunca é reescrito.**

### 6.4 O que cada modo exige de cada provider

| Capacidade | MySQL | Postgres | Mongo |
|---|---|---|---|
| **Do zero:** append + concorrência | `FOR UPDATE` + índice único | idem | `findOneAndUpdate` com filtro de versão + índice único |
| **Do zero:** projeção inline | `DbTransaction` | `DbTransaction` | session + transaction (**replica set**; 60 s; doc 16 MB) |
| **Do zero:** projeção assíncrona / ordem global | auto-increment **com gaps fora da ordem de commit**: daemon com *high-water mark* que só avança sobre posições contíguas; gap mais velho que `GapTimeout` = rollback | idem | **change streams** (resume token como checkpoint) |
| **Tabela existente:** escrita + `row_image` | `JSON_OBJECT` com todas as colunas | `row_to_json` | documento inteiro |
| **Tabela existente:** `row_hash` | `MD5(CONCAT_WS('\|', ...))` gerado do mapeamento, **calculado pelo banco** | `md5(concat_ws(...))` | na aplicação (JSON canônico RFC 8785 + SHA-256) |
| **Tabela existente:** lock da linha | `FOR UPDATE` | `FOR UPDATE` | filtro de versão ou hash |
| **Tabela existente:** captura externa | reconciliação (v1); Datastream fica fora da biblioteca (ADR-0006) | reconciliação (v1); logical replication (v2) | change streams (v2) |
| Fase | **MVP** (os dois modos) | **v1** (os dois modos) | **v2** (do zero primeiro) |

Projeções assíncronas relacionais exigem transações de append curtas (a lib aplica timeout de comando) e `GapTimeout`
maior que a transação mais longa possível.

---

## 7. Captura de mudanças externas (só modo tabela existente)

- **`IExternalChangeCapture`** (generaliza o `ILegacyChangeCapture` da POC); v1: **`HashReconciliationCapture`**. Um SELECT
  compara o hash da tabela com `es_streams.row_hash`; cada divergência passa pelo sincronizador, que chama
  `ITrackExternalChanges<TState>` e grava com `source=legacy`, `performed_by=legacy-system`, correlação `legacy-<uuidv7>`;
- casos: linha alterada, apagada, nova sem stream, recriada após exclusão; mudança só em coluna não mapeada atualiza o hash sem evento;
- **sincronização antes do comando** dentro do `UpdateAsync` (quem vê versão antiga recebe 409);
- **carga inicial** `IBaselineImporter`: `Import(TState)` para cada linha sem stream, marcador em `es_settings`, idempotente e retomável;
- **escala:** lotes por faixa de chave, `.ChangedSince("updated_at")` se existir, **lock distribuído** (`GET_LOCK` / advisory lock);
- **risco do hash:** canonicalização por tipo gerada pelo dialeto; testada por tipo de coluna;
- **v2, mesmo contrato:** Datastream (entrega em GCS/BigQuery, não direto no Pub/Sub; validar com o time de GCP),
  Postgres logical replication, Mongo change streams. Sem MySqlCdc (sem manutenção).

---

## 8. Integração e outbox (v1)

- **`es_outbox`** gravada na mesma transação do append, nos dois modos (sem dual write);
- dispatcher `BackgroundService` com `SELECT ... FOR UPDATE SKIP LOCKED`, lease, tentativas e backoff;
- envelope **CloudEvents 1.0** (JSON) com extensões `correlationid` e `causationid`;
- **nada vai para o outbox por padrão**: o consumidor registra `IIntegrationEventMapper<TDomainEvent>` com o contrato público
  (evento de domínio não vaza como contrato de integração);
- publishers: RabbitMQ (RabbitMQ.Client 7) na v1, Google Pub/Sub na v2. Sem MassTransit (v9 comercial);
  quem quiser bus completo pode usar Wolverine (MIT) sobre o outbox;
- entrega **at-least-once**; consumidor com inbox ou deduplicação por `id`.

---

## 9. Testes

**Para consumidores (`Marraia.EventSourcing.Testing`):**

```csharp
AggregateSpec<Invoice>
    .Given(new InvoiceIssued(id, cust, total))
    .When(i => i.Cancel("duplicada"))
    .Then(new InvoiceCancelled(id, "duplicada"));      // ou .Throws<DomainException>()
```

- `InMemoryEventStore`, `FakeTimeProvider`;
- `ProjectionSpec<TProjection>` (eventos → linhas esperadas);
- `StateTableSpec<TState>` valida o mapeamento contra banco real (Testcontainers), incluindo `NOT NULL` não mapeadas;
- fixtures de compatibilidade: um JSON gravado por `(event_type, schema_version)` que precisa continuar desserializando.

**Da biblioteca:**
- **`EventStoreContractTests<TFixture>`** roda os mesmos cenários em todos os providers (e é publicada para providers de terceiros):
  - núcleo: append/leitura, expected version, corrida de N writers, idempotência, rollback total quando a projeção falha;
  - do zero: `ProjectState`, inline, daemon assíncrono com gaps/rollback/restart, rebuild;
  - tabela existente: INSERT/UPDATE/DELETE físico e lógico, restore via `row_image`, colunas não mapeadas, hash por tipo,
    alteração externa via SQL cru → sincronização e reconciliação, baseline;
  - serialização: `decimal`, `DateOnly`, instantes, enums, upcasting;
  - outbox: claim concorrente com `SKIP LOCKED`;
- **compatibilidade de formato gravado:** dumps de versões anteriores precisam ser lidos pela atual (portão de merge);
- Testcontainers: MySQL 8.0, Postgres e Mongo em `--replSet`.

---

## 10. Roadmap

Esforço para **um dev sênior dedicado** (com duas pessoas, cerca de 60% do prazo).

| Fase | Entra | Pronto quando | Esforço |
|---|---|---|---|
| **Fase 0** | repositório, CI, Central Package Management, scripts de schema versionados, JSON congelado, ADR-001 | CI verde com Testcontainers MySQL | 1 semana |
| **MVP (0.x)** | Abstractions; Core (`[EventType]`, serializer, repositório, metadados, history/diff/audit, **projeções inline**); Relational + **MySQL**; **modo tabela existente completo** (`StateTable`, `row_image`, hash, sincronização, reconciliação, baseline, `Validate`); **modo do zero** com `ProjectState` + inline customizadas; Testing; contrato MySQL; **POC migrada como sample** | o sample roda sem a infraestrutura própria da POC, com os testes passando e os dados existentes lidos via override | 8–10 semanas |
| **v1.0** | **projeções assíncronas** (daemon, HWM com gaps, checkpoints, rebuild); **PostgreSql** (os dois modos); upcasting; outbox + RabbitMQ (CloudEvents); AspNetCore; lock distribuído e `ChangedSince`; `GenerateScript` para GMUD; PublicApiAnalyzers; documentação por modo; NuGet publicado | contrato verde em MySQL e Postgres; **um segundo sistema real** em produção (idealmente um em cada modo) | +8–10 semanas |
| **v1.x** | graduação documentada; transação ambiente do EF Core; provider Google Cloud KMS | sob demanda | 2–4 semanas |
| **v2** | **MongoDb** (do zero primeiro); source generators; Google Pub/Sub; capturas via Datastream, Npgsql replication e change streams; crypto-shredding (LGPD); snapshots (se medições pedirem); arquivamento; projeção de auditoria materializada; multi-tenancy | sob demanda | 10–14 semanas |

**Migração da POC para sample (dentro do MVP):**
1. copiar a POC (`feature/mysql-read-model`) para `samples/Payments`, com `ProjectReference` durante o MVP;
2. `PaymentSnapshot` vira `PaymentState : IHasState`; `RecordChangeFromOutside` e similares implementam `ITrackExternalChanges`;
3. apagar da POC: `EventTypeRegistry`, `EventSerializer`, `MySqlEventStore`, `MySqlPaymentRepository`, `LegacySynchronizer`,
   `ReconciliationChangeCapture`, `BaselineImporter`, `EventStoreSchema`, `PaymentTimeline`, `PaymentComparer`;
4. `PaymentsTable` vira configuração fluent; handlers ficam mais finos; `LegacyProcessSimulator` continua (só demo);
5. manter `payment_events` e `payment_streams` via override, com migração **aditiva** (`stream_type` default `'payment'`, `metadata`, `causation_id`);
6. adicionar ao sample uma entidade nova no modo do zero (ex.: `Refund`) com `ProjectState` e, na v1, uma projeção assíncrona;
7. depois da v1, a POC passa a consumir o pacote do NuGet; a `main` (Mongo) serve de referência para o provider Mongo da v2.

---

## 11. Riscos e decisões em aberto

| Risco | Mitigação |
|---|---|
| Ordem global e gaps nas projeções assíncronas | HWM com detecção de gaps, timeout de transação, testes de contrato; change streams no Mongo |
| Normalização do `row_hash` divergente entre tipos | hash calculado pelo banco, `hash_version`, testes por tipo de coluna |
| Escala da reconciliação | lotes, `ChangedSince`, lock distribuído |
| Formato gravado congelado | schema versionado, JSON congelado, fixtures de compatibilidade, upcasters, SemVer rígido |
| Replay por partição lento na auditoria | medir; projeção de auditoria materializada na v2 |
| Bus factor e feature creep | dono nomeado, ADRs, escopo da seção 1 aplicado com firmeza |
| Usar a lib onde o Marten é melhor | seguir a regra da seção 3 |

**Decisões** (as respondidas estão na seção 13):
1. ~~**Propriedade e publicação**~~ → decidido: biblioteca pessoal, MIT, NuGet.org (seção 13).
2. ~~**Mongo**~~ → decidido: haverá consumidores; v2 com data (seção 13).
3. ~~**Chaves `AUTO_INCREMENT`**~~ → decidido: `AUTO_INCREMENT` ou GUID com índice (seção 13).
4. **Tabelas do event store:** compartilhadas com `stream_type` (recomendado) ou um par por agregado?
5. ~~**Schema em produção**~~ → decidido: sempre por script gerado (seção 13).
6. ~~**LGPD**~~ → decidido: alguns eventos terão dados pessoais (seção 13.2).
7. **Volume esperado no modo do zero:** eventos/s e número de projeções assíncronas (define `GapTimeout` e quando recomendar Marten).
8. ~~**Dono da biblioteca**~~ → decidido: o autor (seção 13).

---

## 12. ADR-001: Biblioteca `Marraia.EventSourcing` com dois modos sobre o mesmo núcleo

- **Status:** aceito (dez/2026), com as decisões da seção 13.
- **Contexto:** há entidades cujo estado vive em tabelas existentes que não podem mudar de estrutura (DELETE físico, sem
  triggers por GMUD, sem Debezium/Kafka) e que processos legados alteram diretamente; e há entidades novas que podem nascer
  com event sourcing puro. Produção em Google Cloud SQL (MySQL), com RabbitMQ e possivelmente Pub/Sub; sem dependências
  comerciais (MassTransit v9) nem sem manutenção (MySqlCdc). A POC provou em MySQL: eventos e tabela existente na mesma
  transação, `row_image`, `row_hash`, sincronização antes do comando, reconciliação, carga inicial e histórico/diff/auditoria
  por replay. Marten (só Postgres), KurrentDB (servidor separado) e Eventuous não cobrem MySQL nem o cenário de tabela existente.
- **Decisão:** criar a biblioteca genérica `Marraia.EventSourcing.*` em repositório próprio, `net10.0`, com dois modos de
  primeira classe já na v1 sobre o mesmo núcleo (agregado, store, repositório, metadados, histórico/diff/auditoria, motor de
  projeções, outbox): **tabela existente** (`StateTable`, nunca altera a estrutura, com `row_image`, hash, sincronização,
  reconciliação e carga inicial) e **do zero** (`EventSourcedOnly`, com projeções inline no MVP e assíncronas com checkpoint
  na v1, ou nenhuma). Providers: MySQL (MVP), Postgres (v1), Mongo (v2). Nomes de evento por atributo, infraestrutura no
  fluent. Schema SQL versionado como fonte única, `Validate` por padrão. JSON congelado com `decimal` sem perda. Publicação
  só via outbox, em CloudEvents.
- **Alternativas consideradas:** Marten para tudo (sem MySQL nem tabela existente); KurrentDB (sem transação com o banco do
  sistema, custo operacional); Eventuous (sem MySQL nem cenário legado); copiar a POC em cada sistema (duplicação e
  divergência); duas bibliotecas, uma por modo (núcleo duplicado, sem caminho de graduação).
- **Consequências:**
  - (+) modelo único na empresa, com histórico e auditoria prontos; adoção incremental em sistemas legados; graduação sem migrar eventos;
  - (−) custo de manutenção próprio e bus factor;
  - (−) ordem global e projeções assíncronas passam a ser responsabilidade nossa (suíte de contrato como portão de qualidade);
  - (−) Postgres em sistema novo com projeções assíncronas pesadas continua mais bem atendido pelo Marten (recomendação registrada).

---

## 13. Decisões tomadas (dez/2026) e o que elas mudam

| # | Decisão | Impacto no plano |
|---|---|---|
| 1 | **A biblioteca é pessoal** | repositório público, licença **MIT**, publicação no **NuGet.org** com o prefixo `Marraia.*` reservado |
| 2 | **Haverá sistemas usando Mongo** | o provider Mongo deixa de ser "só com consumidor real": entra na **v2 com data**, primeiro o modo do zero, depois o modo tabela existente (coleção existente) |
| 3 | **Chaves das tabelas existentes: `AUTO_INCREMENT` ou GUID com índice** | suporte a `AUTO_INCREMENT` sobe da v1.x para o **MVP** (ver 13.1) |
| 4 | **Tabelas do event store** (não decidido) | segue o padrão recomendado: tabelas compartilhadas com `stream_type` e override por stream; para tipos de volume muito alto, tabelas próprias por stream type (ver 13.3) |
| 5 | **Schema em produção sempre por script gerado** (GMUD) | `SchemaCreation.Validate` é o padrão em produção; `GenerateScript` sobe da v1 para o **MVP** |
| 6 | **Eventos podem ter dados pessoais, em alguns casos** | proteção de dados pessoais (crypto-shredding) **projetada no MVP** (schema e atributos) e **implementada na v1** (ver 13.2) |
| 7 | **Volume ainda indefinido, pode ser grande** | particionamento das tabelas de eventos, arquivamento e Datastream para a captura do legado entram no plano (ver 13.3) |
| 8 | **Dono:** o próprio autor | ADRs e testes de contrato continuam obrigatórios para reduzir o risco de uma pessoa só |

### 13.1 Chave `AUTO_INCREMENT` no modo tabela existente (MVP)

O problema: com `AUTO_INCREMENT`, a chave só existe **depois** do `INSERT`, mas o evento de criação precisa saber de qual
stream ele é.

A solução, dentro da mesma transação:

1. o agregado é criado **sem id** (`CreateAsync(factory)`) e gera seus eventos;
2. a biblioteca faz o `INSERT` na tabela sem a coluna da chave e lê `LAST_INSERT_ID()` (Postgres: `RETURNING`);
3. a biblioteca atribui o id ao agregado (`AggregateRoot.AssignId`, interno) e grava o stream e os eventos com esse id;
4. commit. Se qualquer passo falhar, o `INSERT` também é desfeito.

**Regra de modelagem que isso exige:** o **id do stream fica no envelope** do evento (`stream_id`), e os eventos **não
repetem o id** no payload. Na POC, `PaymentId` aparece dentro dos eventos; na biblioteca isso deixa de ser necessário.

| Tipo de chave | Como o stream é identificado | Observação |
|---|---|---|
| GUID com índice único | o próprio GUID, gerado pela aplicação | caminho mais simples; recomendado para tabelas novas |
| `AUTO_INCREMENT` | o valor gerado no `INSERT`, guardado como texto em `stream_id` | criação em duas etapas dentro da transação (acima) |
| Mongo | `ObjectId` ou GUID | não existe auto-incremento |

O startup valida que a chave mapeada é PK, `AUTO_INCREMENT` ou índice único.

### 13.2 Dados pessoais (LGPD): crypto-shredding

Eventos são imutáveis, mas o titular pode pedir para ser esquecido. A saída é **criptografar os dados pessoais com uma chave
por titular** e, para esquecer, **apagar a chave**: os eventos continuam lá, mas os campos pessoais ficam ilegíveis.

```csharp
[EventType("customer-registered")]
public sealed record CustomerRegistered(
    [property: DataSubject] Guid CustomerId,     // de quem são os dados
    [property: PersonalData] string Name,        // criptografado com a chave do titular
    [property: PersonalData] string Email,
    string Segment) : IDomainEvent;              // não pessoal: fica em claro

await personalData.ForgetAsync(subjectId: customerId, ct);   // apaga a chave; leituras mostram "[removido]"
```

- **Opt-in por campo:** só os campos marcados com `[PersonalData]` são criptografados. Eventos sem dados pessoais não pagam nada.
- **Tabela nova `es_subject_keys`** (titular, chave criptografada, data de criação, data de esquecimento).
- **A chave do titular é protegida por uma chave-mestra** fornecida por `IKeyEncryptionProvider`: em dev, uma chave de
  configuração; em produção, **Google Cloud KMS** (pacote próprio).
- **`row_image` também:** colunas marcadas como pessoais no mapeamento (`.Column(..., personal: true)`) são criptografadas
  na imagem da linha guardada no evento.
- **Fora do alcance da biblioteca:** a própria tabela existente (modo tabela existente). Apagar ou anonimizar o dado
  nela continua sendo responsabilidade do sistema; o que a biblioteca garante é que **o histórico** também esquece.
- **Histórico e diff de um titular esquecido:** campos pessoais aparecem como `[removido]`; o resto do histórico continua válido.

Fases: **MVP** traz os atributos, a tabela `es_subject_keys` no schema e o ponto de extensão no serializer (para não precisar
mudar o formato gravado depois); **v1** traz a criptografia, o `ForgetAsync` e o provider de chave por configuração;
**v1.x** traz o provider do Google Cloud KMS.

### 13.3 Volume grande

São dois problemas diferentes, com soluções diferentes:

| Problema | Solução |
|---|---|
| **A tabela de eventos cresce muito** | particionamento, arquivamento e tabelas por stream type |
| **A reconciliação do legado fica cara** (lê a tabela existente inteira) | `ChangedSince`, lotes e, para volume grande, **Google Datastream** no lugar da reconciliação |

**O Datastream não resolve o volume do event store:** ele só substitui a reconciliação na captura das alterações que o legado
faz direto na tabela. Para o crescimento da tabela de eventos, o caminho é o particionamento.

**Particionamento no MySQL tem uma restrição importante:** toda chave única precisa conter a coluna de particionamento.
Por isso:

- **`PARTITION BY KEY(stream_id)`** (hash) é compatível com a unicidade `(stream_type, stream_id, version)` e com o
  `FOR UPDATE` por stream. Distribui escrita e leitura, e um stream inteiro fica numa partição só. A unicidade do `event_id`
  passa a ser por stream (`UNIQUE(stream_id, event_id)`), o que basta para idempotência.
- **Particionar por data (`occurred_at`) não é recomendado no MySQL:** quebraria a unicidade por stream, que é a principal
  garantia de concorrência.
- **Arquivamento** (v2): streams encerrados há mais de N meses são movidos para `es_events_archive` (mesma estrutura); a
  leitura de histórico consulta as duas tabelas. Resolve retenção e custo sem quebrar garantias.
- **Tabelas por stream type:** um tipo de altíssimo volume pode ter `es_events_<tipo>` própria (já previsto pelo override).
- **No Postgres**, particionamento declarativo tem a mesma regra de chaves únicas; a recomendação é a mesma (hash por stream).
- **Outras medidas para volume:** projeções assíncronas em vez de inline para leituras pesadas, réplica de leitura do Cloud SQL
  para histórico e auditoria, e snapshots só se o replay de streams longos for medido como gargalo.

`GenerateScript` passa a aceitar `.Partitioned(partitions: 16)` para gerar o DDL particionado. Medir antes: com os índices
certos, uma tabela de eventos sem particionamento atende dezenas de milhões de linhas.

### 13.4 Roadmap ajustado

| Fase | O que muda |
|---|---|
| **MVP** | + chave `AUTO_INCREMENT` no modo tabela existente; + `GenerateScript`; + atributos `[PersonalData]`/`[DataSubject]` e tabela `es_subject_keys` (sem criptografia ainda). Esforço: **9–11 semanas** |
| **v1** | + crypto-shredding com provider por configuração e `ForgetAsync`; + `.Partitioned()` no script; + `ChangedSince` e lock distribuído (já previstos). Esforço: **+9–11 semanas** |
| **v1.x** | + provider Google Cloud KMS; graduação documentada; transação ambiente do EF Core |
| **v2** | **Mongo com data** (do zero primeiro, depois coleção existente); Datastream; arquivamento de streams; demais itens já previstos |

### 13.5 Ainda em aberto

- **Volume esperado** por sistema (eventos por dia, tamanho dos streams): define se o particionamento já nasce ligado.
- **Qual o primeiro sistema real** a usar a biblioteca depois da POC (ajuda a priorizar o modo e o banco).

---

## 14. Decisões de dez/2026 (2ª rodada): modos, estilos, bancos e Marraia.MySql

A biblioteca foi criada em **[marraia/marraia-eventsourcing](https://github.com/marraia/marraia-eventsourcing)** (Fase 0 concluída).
O guia de uso dos dois modos e o ADR-0001 de lá passam a ser a referência; esta seção resume o que mudou em relação às seções 1 a 13.

| Tema | Decisão |
|---|---|
| Nomes dos modos | **Event Sourcing** (`AddEventSourced`, eventos são a verdade) e **Histórico de eventos** (`AddEventJournal`, a tabela existente é a verdade do estado). O segundo não é Event Sourcing estrito, e a documentação diz isso |
| Estilos do Histórico de eventos | **B (principal):** o sistema grava a tabela com o próprio repositório e chama `RecordAsync(id, evento)` na mesma transação; a biblioteca lê a linha e monta estado, cópia e impressão digital. **A:** o repositório da biblioteca grava tabela e evento a partir de um agregado (o que a POC faz) |
| Exclusão no estilo B | `RecordAsync` **antes** do DELETE, para a biblioteca ainda conseguir ler a linha |
| Bancos diferentes | **controle de escrita** (`es_streams`, `es_outbox`) sempre no banco do estado; **log de eventos** no mesmo banco (mesma transação) ou em outro (outbox, segundos). O código do sistema não muda |
| Pacotes | família separada `Marraia.EventSourcing.*`; `Marraia.MySql`/`Postgres`/`MongoDb` continuam como estão |
| Marraia.MySql | pacote ponte `Marraia.EventSourcing.MarraiaMySql` (conexão e transação do `IUnitOfWork`); provider MySQL funciona com MySqlConnector e MySql.Data; recomendação de uma `Marraia.MySql` 4.0 com MySqlConnector e sem o modo singleton |
| Volume | `es_events` já nasce com chaves compatíveis com `PARTITION BY KEY(stream_id)` (testado: particiona depois sem mudar chaves) |
| Primeiro consumidor | a POC, num repositório próprio (`poc-eventsourcing-library`), sem mexer neste |
