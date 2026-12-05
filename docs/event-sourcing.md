# Event Sourcing neste projeto: como saber tudo o que aconteceu com cada pagamento

> **Nota:** este documento explica os conceitos com a implementação própria da POC original
> (tabelas `payment_events`/`payment_streams`). Nesta POC, essa parte é feita pela biblioteca
> Marraia.EventSourcing (tabelas `es_*`): veja [usando-a-biblioteca.md](usando-a-biblioteca.md).

> Este documento explica como o Event Sourcing funciona nesta POC. O foco é a pergunta principal:
> **"como saber todas as alterações e exclusões que o cliente fez nos pagamentos dele?"**
>
> **Nesta branch (`feature/mysql-read-model`)**, como na aplicação real, a tabela **`payments` do MySQL** continua sendo a
> base principal, com a mesma estrutura e DELETE físico. O histórico vem de um **event store em tabelas novas do mesmo
> MySQL**, gravado na mesma transação. A seção [9](#9-na-aplicação-real-payments-no-mysql-histórico-no-event-store)
> explica a decisão, o tratamento dos processos legados e as alternativas (MongoDB, CDC, Google Datastream).

---

## 1. O problema

Num modelo tradicional (CRUD), a tabela de pagamentos guarda só **a última versão** de cada registro:

| Operação do cliente | O que acontece no banco (CRUD) | O que se perde |
|---|---|---|
| Inclui pagamento de R$ 1.500 | `INSERT` | — |
| Corrige para R$ 1.550 | `UPDATE amount = 1550` | que o valor era R$ 1.500 |
| Muda a data e o método | `UPDATE ...` | data e método originais |
| Exclui o pagamento | `DELETE` | **o registro inteiro** |

Depois disso, não há como responder:

- O cliente alterou esse pagamento? Quantas vezes?
- Qual era o valor original?
- Quem excluiu, quando e por quê?
- O que o cliente mudou nos pagamentos dele no último mês?

As soluções paliativas mais comuns são tabela de log, trigger de auditoria e colunas `updated_at`/`deleted_at`.
Todas têm o mesmo defeito: **o log é secundário**. Ele pode ficar dessincronizado, alguém pode esquecer de gravá-lo,
e ele raramente guarda o *motivo* da mudança.

## 2. A ideia do Event Sourcing

> **Em vez de guardar o estado, guardamos os fatos que levaram até ele.**

Pense num extrato bancário. O banco não guarda só o saldo: guarda cada lançamento, e o saldo é
a soma deles. Ninguém apaga um lançamento errado; faz-se um *estorno*, que é um novo lançamento.

Neste projeto:

- Cada operação do cliente vira um **evento**, um fato no passado e imutável.
- Os eventos de um pagamento formam o **stream** dele, numerado por **versão** (1, 2, 3...).
- O **estado atual** é calculado aplicando os eventos em ordem.
- **Nada é atualizado nem apagado no event store.** Só se acrescentam eventos (*append-only*).
  A tabela `payments` continua sendo atualizada (e apagada), mas sempre na mesma transação de um evento.

Assim, **o histórico deixa de ser um log paralelo e passa a ser a própria fonte da verdade.**
Não existe estado sem histórico: se o pagamento existe, a história dele existe.

```
Estado(v) = aplicar(evento 1) → aplicar(evento 2) → ... → aplicar(evento v)
```

## 3. Os eventos de um pagamento

Ficam em `src/Payments.Domain/Payments/Events/PaymentEvents.cs`:

| Evento | Quando acontece | O que carrega |
|---|---|---|
| `PaymentRegistered` | o cliente inclui um pagamento | valor, moeda, data, método, descrição, cliente |
| `PaymentAmended` | o cliente altera um pagamento | **os novos valores** + motivo (opcional) |
| `PaymentDeleted` | o cliente exclui | motivo (**obrigatório**) |
| `PaymentRestored` | a exclusão é desfeita | motivo (opcional) |
| `PaymentImported` | carga inicial: a linha já existia em `payments` | os dados encontrados |
| `PaymentRegisteredOutsideApi` / `PaymentChangedOutsideApi` / `PaymentDeletedOutsideApi` | um processo legado gravou direto na tabela (seção 9) | os dados encontrados na tabela |

```csharp
public sealed record PaymentAmended(
    Guid PaymentId, decimal Amount, string Currency, DateOnly PaymentDate,
    PaymentMethod Method, string? Description, string? Reason) : IDomainEvent;

public sealed record PaymentDeleted(Guid PaymentId, string Reason) : IDomainEvent;
```

Pontos importantes:

- **Excluir gera um evento e um `DELETE` físico na tabela.** O pagamento some de `payments` na hora, mas toda a
  história continua no event store, e ele pode ser restaurado a partir dela.
- Os eventos "fora do sistema" **não passam pelas regras de negócio**: só registram um fato que já aconteceu na tabela.
- Os nomes descrevem **o que aconteceu no negócio** (*Amended*, *Deleted*), não operações de banco (*Updated*).
- **Quem** e **quando** não ficam no evento. Ficam nos **metadados** do envelope (próxima seção).

## 4. Como um evento fica gravado no MySQL

Tabela `payment_events` do banco `payments` (`localhost:13306`). Esta é uma linha real da POC
(uma alteração do pagamento "Aluguel setembro"):

```
id              5                                     -- posição global (para assinantes futuros)
event_id        01a24310-...                          -- id do evento
stream_id       0b7e3c10-0000-4000-8000-000000000001  -- id do pagamento (= payments.payment_id)
version         2                                     -- 2º evento deste pagamento
customer_id     22222222-2222-2222-2222-222222222222  -- permite buscar tudo de um cliente
event_type      payment-amended                       -- nome estável (não é o nome da classe C#)
schema_version  1                                     -- para evoluir o formato (upcasting)
data            {"paymentId":"0b7e3c10-...","amount":990,"currency":"BRL","paymentDate":"2026-09-05",
                 "method":"BankSlip","description":"Aluguel setembro","reason":"reajuste"}
row_image       {"payment_id":"0b7e3c10-...","amount":"990.00",...,"cost_center":"CC-100"}  -- a linha completa
occurred_at     2026-12-04 21:58:13.9                 -- auditoria
performed_by    maria
correlation_id  0HNQI...:00000001
source          api                                   -- api | import | legacy
```

| Índice | Para quê |
|---|---|
| `ux_stream_version` (único) em `stream_id + version` | impede que duas operações gravem a mesma versão (concorrência) |
| `ix_customer_stream` em `customer_id + stream_id + version` | lê rápido todos os eventos de um cliente |
| `ix_customer_occurred` em `customer_id + occurred_at` | auditoria por período |

`data` e `row_image` são `LONGTEXT` com `CHECK (JSON_VALID(...))`: o tipo `JSON` do MySQL normalizaria os números
(decimais viram `double`), e o evento precisa ser guardado exatamente como foi escrito.

## 5. O caminho da escrita: incluir, alterar, excluir

Todo comando segue o mesmo roteiro:

```
1. Ler os eventos do stream           MySqlPaymentRepository.GetAsync (registra antes o que o legado mudou)
2. Reconstruir o pagamento            Payment.FromHistory(eventos)
3. Conferir a versão esperada         VersionGuard (opcional, 409 se divergir)
4. Executar a regra de negócio        payment.Amend(...) / Delete(...) / Restore(...)
5. O agregado gera um novo evento     Raise(new PaymentAmended(...))
6. Gravar o evento + a tabela          MySqlPaymentRepository.SaveAsync (uma transação MySQL)
```

Exemplo do caso de uso de alteração (`AmendPaymentHandler`):

```csharp
var payment = await repository.GetAsync(command.PaymentId, ct);   // passos 1 e 2
VersionGuard.EnsureExpectedVersion(payment, command.ExpectedVersion); // passo 3

var newDetails = PaymentDetails.Create(...);                       // valida os dados novos
payment.Amend(newDetails, command.Reason);                         // passos 4 e 5
await repository.SaveAsync(payment, ct);                           // passo 6
```

E a regra no agregado (`Payment.cs`):

```csharp
public void Amend(PaymentDetails newDetails, string? reason)
{
    EnsureNotDeleted("alterar");                 // pagamento excluído não pode ser alterado
    if (newDetails == Details)                   // nada mudou? então não há fato novo
        throw new DomainException("Nenhuma alteração foi informada...");

    Raise(new PaymentAmended(Id, newDetails.Amount, ..., reason));
}
```

Há uma separação importante dentro do agregado:

- **Métodos de comando** (`Amend`, `Delete`...) **decidem**: validam as regras e geram o evento.
- **`When(evento)`** **só aplica**: muda o estado, sem validar nada. É ele que roda ao reconstruir o histórico.

```csharp
protected override void When(IDomainEvent @event)
{
    switch (@event)
    {
        case PaymentRegistered e: Id = e.PaymentId; CustomerId = e.CustomerId; Details = ...; break;
        case PaymentAmended e:    Details = ...; break;
        case PaymentDeleted:      IsDeleted = true; break;
        case PaymentRestored:     IsDeleted = false; break;
    }
}
```

**Quem e quando:** o `MySqlPaymentRepository` monta os metadados no momento de gravar.
O usuário vem do `IRequestContext` (header `X-User-Id`) e a hora vem do `TimeProvider`.
Assim, **nenhum evento é gravado sem autor e sem data**.

## 6. O caminho da leitura: como as mudanças são descobertas

Esta é a parte que resolve o problema. **O diff não fica gravado.** Ele é **calculado** a partir dos eventos,
em três passos.

### Passo 1: reproduzir o stream e fotografar cada versão

`Payment.ReplayVersions(eventos)` aplica os eventos um a um e guarda um *snapshot* (fotografia)
do estado depois de cada um:

```csharp
public static IReadOnlyList<PaymentSnapshot> ReplayVersions(IEnumerable<IDomainEvent> history)
{
    var payment = new Payment();
    var snapshots = new List<PaymentSnapshot>();
    foreach (var @event in history)
    {
        payment.Apply(@event);
        snapshots.Add(payment.ToSnapshot());   // estado completo na versão N
    }
    return snapshots;
}
```

### Passo 2: comparar duas fotografias campo a campo

`PaymentComparer.Compare(antes, depois)` devolve só os campos que mudaram, com o valor anterior e o novo:

```csharp
AddIfChanged(changes, "amount",      from?.Details.Amount,      to.Details.Amount);
AddIfChanged(changes, "currency",    from?.Details.Currency,    to.Details.Currency);
AddIfChanged(changes, "paymentDate", from?.Details.PaymentDate, to.Details.PaymentDate);
AddIfChanged(changes, "method",      from?.Details.Method,      to.Details.Method);
AddIfChanged(changes, "description", from?.Details.Description, to.Details.Description);
AddIfChanged(changes, "isDeleted",   from.IsDeleted,            to.IsDeleted);
```

A comparação é explícita, sem reflection. Se alguém renomear uma propriedade, o código para de compilar,
e a auditoria não quebra em silêncio.

### Passo 3: juntar o diff com os metadados

`PaymentTimeline` (camada Application) junta tudo: para cada evento, compara a versão `N-1` com a `N`
e acrescenta **tipo da operação, quem, quando e motivo**. O resultado é uma `HistoryEntry`.

### Exemplo real, passo a passo

O pagamento "Aluguel novembro" passou por estas operações:

| Versão | Evento | Quem | Estado depois do evento | Diff em relação à versão anterior |
|---|---|---|---|---|
| 1 | `PaymentRegistered` | maria | R$ 1.500 · 05/11 · Pix | todos os campos: `null → valor` |
| 2 | `PaymentAmended` "Valor com multa" | maria | **R$ 1.550** · 05/11 · Pix | `amount: 1500 → 1550` |
| 3 | `PaymentAmended` "Data errada" | joao | R$ 1.550 · **07/11** · **Transferência** | `paymentDate: 05/11 → 07/11`, `method: Pix → BankTransfer` |
| 4 | `PaymentDeleted` "Lançado em duplicidade" | maria | **excluído** | `isDeleted: false → true` |

Comparando **versões não vizinhas** (`/compare?from=1&to=4`), as diferenças se acumulam:

```json
"changes": [
  { "field": "amount",      "from": 1500.00,      "to": 1550.00 },
  { "field": "paymentDate", "from": "2026-11-05", "to": "2026-11-07" },
  { "field": "method",      "from": "Pix",        "to": "BankTransfer" },
  { "field": "isDeleted",   "from": false,        "to": true }
]
```

## 7. As perguntas do negócio e onde estão as respostas

| Pergunta | Endpoint | O que devolve |
|---|---|---|
| O que aconteceu com **este** pagamento? | `GET /payments/{id}/history` | cada versão com tipo, quem, quando, motivo e campos `de → para` |
| Como ele estava **antes**? | `GET /payments/{id}?version=1` | o estado exato numa versão passada |
| O que mudou **entre** dois momentos? | `GET /payments/{id}/compare?from=1&to=3` | as duas fotografias e o diff acumulado |
| O que o cliente fez em **todos** os pagamentos dele? | `GET /customers/{id}/payments/audit` | linha do tempo cronológica e resumo |
| Quais pagamentos ele **excluiu**? | `.../audit?changeType=Deleted` | só as exclusões, com o motivo |
| O que ele **alterou no mês**? | `.../audit?from=2026-11-01&to=2026-11-30&changeType=Amended` | alterações no período |
| Quais pagamentos estão **ativos hoje**? | `GET /customers/{id}/payments` | a tabela `payments` (sempre atualizada) |
| E os excluídos? | `GET /customers/{id}/payments/deleted` | reconstruídos do event store, com quem excluiu, quando e por quê |
| O que foi mexido **fora do sistema**? | histórico e auditoria, entradas com `source = legacy` | mudanças feitas direto na tabela, detectadas pela reconciliação |

### A trilha de auditoria do cliente

`GET /customers/{customerId}/payments/audit` é a visão mais completa do problema. Ela:

1. lê **todos** os eventos do cliente (`ReadByCustomerAsync`);
2. agrupa por pagamento e monta a `PaymentTimeline` de cada um;
3. junta todas as entradas numa única linha do tempo, em ordem cronológica;
4. aplica os filtros (`from`, `to`, `changeType`) e calcula um resumo:

```json
"summary": { "paymentsAffected": 2, "registered": 2, "amended": 2, "deleted": 1, "restored": 0,
             "imported": 0, "outsideSystem": 1 }
```

> **Detalhe sutil:** o filtro de período é aplicado **depois** de montar o diff. Se uma alteração
> aconteceu em dezembro, mas o valor anterior foi gravado em novembro, o diff continua correto
> (`1500 → 1550`), mesmo pedindo só dezembro. Um log comum filtrado por data não teria o "antes".

## 8. Garantias que o desenho oferece

| Garantia | Como é obtida |
|---|---|
| **Nada se perde do histórico** | `payment_events` só recebe `INSERT`; excluir grava `PaymentDeleted` com a linha completa antes do `DELETE` |
| **Tabela e histórico nunca divergem por causa da API** | evento, `payments` e `payment_streams` na **mesma transação** |
| **Toda mudança tem autor, data e motivo** | metadados em todo evento; exclusão exige motivo; mudanças do legado ficam marcadas como `legacy` |
| **Ninguém sobrescreve a alteração do outro sem saber** | versão em `payment_streams` (`UPDATE ... WHERE version = esperada`), índice único `(stream_id, version)` e `expectedVersion` (409) |
| **A API nunca sobrescreve o legado sem registrar** | verificação do `row_hash` antes de cada comando (registra a mudança e devolve 409) |
| **Restaurar devolve a linha idêntica** | `row_image` com todas as colunas, inclusive as que só o legado usa |
| **O histórico não fica poluído** | alteração sem mudança real é rejeitada (422) |
| **Histórico antigo sempre carrega** | `PaymentDetails.FromHistory` não revalida; regras novas valem só para operações novas |
| **Renomear classes não quebra o banco** | nomes estáveis (`payment-amended`) no `EventTypeRegistry` |

## 9. Na aplicação real: `payments` no MySQL, histórico no event store

> **Restrições da aplicação real** (que definiram o desenho):
> - a tabela **`payments` do MySQL é a base principal**: vários processos dependem dela, então a **estrutura não muda**
>   (nada de coluna de versão) e o **DELETE continua físico**;
> - o cliente vê **sempre o dado atual**, e o excluído **some na hora**;
> - o histórico precisa ser **Event Sourcing de verdade**, e restaurar um excluído deve usar **só o event store**;
> - **sem trigger** (dependem de GMUD) e **sem Debezium/Kafka** neste momento;
> - processos legados continuam gravando direto na tabela; **alguns segundos** de atraso no histórico são aceitáveis.

### ADR-001: event store em tabelas novas do mesmo MySQL

**Decisão.** O event store fica em **tabelas novas no mesmo banco** da tabela `payments`. Cada comando grava,
**numa única transação**, o evento, a mudança na tabela `payments` (INSERT, UPDATE ou DELETE físico) e a versão do stream.

**Alternativa descartada: event store no MongoDB.** Não existe transação entre MySQL e MongoDB. Restariam duas opções,
ambas piores para essas restrições:

| | Event store no MySQL (escolhido) | Event store no MongoDB |
|---|---|---|
| `payments` atualizada | na mesma transação do evento | na mesma transação de uma outbox; o evento chega ao Mongo em segundos |
| Histórico diverge da tabela por causa da API? | **nunca** | não, se houver outbox + worker; **sim**, se gravar nas duas bases direto ("dual write") |
| Peças a mais | nenhuma | outbox, worker, reenvio, limpeza da outbox, detecção de divergência |
| Restaurar um excluído | sempre possível (mesmo banco) | depende de o Mongo estar no ar e em dia |
| Event Sourcing "de verdade" | sim, os eventos são a fonte do histórico | na prática o MySQL garante tudo e o Mongo vira cópia |

**Volume.** Uma tabela append-only com índice por `(stream_id, version)` e por cliente aguenta dezenas de milhões de linhas
no MySQL sem esforço. Se crescer muito, há particionamento por data e arquivamento. Se um dia quiserem o MongoDB
(analytics, arquivo), ele pode ser **alimentado a partir de `payment_events`** depois, sem mexer no núcleo.

**Consequências.** `payments` continua idêntica e sempre atualizada; a versão e o controle de concorrência ficam em
`payment_streams`; o que o legado grava direto na tabela precisa ser **capturado** (próximas seções).

### As tabelas

```
payments          (já existe; estrutura intocada)  estado atual, lido pelos processos de hoje
payment_streams   (nova)  1 linha por pagamento: versão, status (active/deleted), row_hash
payment_events    (nova)  append-only: 1 linha por evento, com metadados e imagem da linha
event_store_settings (nova)  marcadores (ex.: carga inicial concluída)
```

O DDL completo está em `src/Payments.Infrastructure/MySql/EventStoreSchema.cs` (a API cria as tabelas se não existirem).

### O que cada comando faz, numa transação só

| Comando | `payment_events` | `payments` (tabela legada) | `payment_streams` |
|---|---|---|---|
| Incluir | `INSERT` `PaymentRegistered` | `INSERT` | cria com versão 1 |
| Alterar | `INSERT` `PaymentAmended` | `UPDATE` só das colunas do domínio | versão + 1, novo `row_hash` |
| Excluir | `INSERT` `PaymentDeleted` **com a linha completa** | **`DELETE` físico** | versão + 1, `status = deleted` |
| Restaurar | `INSERT` `PaymentRestored` | **recria a linha** a partir da última imagem no event store | versão + 1, `status = active` |

```csharp
// MySqlPaymentRepository.SaveAsync (resumido)
await using var tx = await connection.BeginTransactionAsync(ct);
var stream = await StreamsTable.GetForUpdateAsync(connection, tx, payment.Id, ct);   // trava e confere a versão
// ...se o legado mexeu na linha depois do carregamento → 409 (nada é gravado)
await PaymentsTable.DeleteAsync(connection, tx, payment.Id, ct);                     // ex.: excluir
await MySqlEventStore.AppendAsync(connection, tx, ..., payment.UncommittedEvents, metadata, rowImage, state, ct);
await tx.CommitAsync(ct);                                                            // tudo ou nada
```

**Colunas que só o legado conhece** (na POC, `cost_center`) não existem no domínio, mas sobrevivem:
o `UPDATE` não toca nelas e cada evento guarda a **imagem completa da linha** (`row_image`), usada para recriá-la no Restore.

### Quem responde o quê

| Pergunta | De onde vem |
|---|---|
| Quais pagamentos o cliente tem hoje? Qual o valor atual? | tabela **`payments`** (sempre atualizada) |
| Quais foram excluídos? Por quem, quando e por quê? | **event store** (`/customers/{id}/payments/deleted`): a linha não existe mais em `payments` |
| O que mudou, quem mudou, como estava na v2, diff entre versões | **event store** (replay + `PaymentComparer`) |
| Trilha de auditoria do cliente, inclusive o que foi feito fora do sistema | **event store** |

### Processos legados: o que é gravado direto na tabela

Se um processo antigo faz `UPDATE`, `DELETE` ou `INSERT` direto em `payments`, a tabela muda e nenhum evento é gravado.
Sem tratar isso, o histórico ficaria incompleto. A POC trata em dois pontos, **sem trigger**:

1. **Impressão digital.** Toda vez que a API grava, guarda em `payment_streams.row_hash` um MD5 das colunas do domínio,
   calculado pelo próprio MySQL.
2. **Reconciliação periódica** (`ReconciliationChangeCapture`, a cada 10s na POC). Três `SELECT`s encontram as divergências:
   - linha com hash diferente → `PaymentChangedOutsideApi` (com os valores encontrados);
   - stream ativo sem linha → `PaymentDeletedOutsideApi`;
   - linha sem stream → `PaymentRegisteredOutsideApi`.

   Esses eventos têm `source = legacy` e `performedBy = sistema-legado`, e aparecem no histórico e na auditoria
   marcados como **fora do sistema**.
3. **Verificação no comando.** Antes de qualquer comando, o repositório compara a linha real com o hash.
   Se o legado mudou, **registra a mudança primeiro**; quem estava vendo a versão antiga recebe **409** e recarrega.
   Assim a API **nunca sobrescreve uma alteração do legado sem registrá-la**.

Exemplo real de um evento capturado do legado (tabela `payment_events`):

```
event_type     payment-changed-outside-api
version        3
data           {"paymentId":"0b7e3c10-...","amount":1234.56,"currency":"BRL","paymentDate":"2026-09-05",
                "method":"BankSlip","description":"Aluguel setembro"}
row_image      {..., "amount":"1234.56", ..., "cost_center":"CC-100"}
performed_by   sistema-legado
source         legacy
```

**Limites da reconciliação** (aceitos para a POC):
- duas alterações do legado **entre dois ciclos** aparecem como uma só;
- a data registrada é a da **detecção**, não a da alteração;
- não há autor real nem motivo (o banco não sabe quem nem por quê);
- só detecta mudanças nas colunas do domínio (as outras ficam na imagem da linha).

**Carga inicial.** Na primeira execução, cada linha que já existia em `payments` vira um `PaymentImported`
(`IBaselineImporter`, também em `POST /admin/legacy/import-baseline`). É idempotente.

### A captura do legado é plugável

`ILegacyChangeCapture` é o ponto de troca. O formato dos eventos e todo o resto (histórico, diff, auditoria) não mudam.

| | **Reconciliação** (implementada) | **Google Datastream → Pub/Sub** (produção no Cloud SQL) | **Leitura do binlog** (biblioteca ou própria) | **Debezium Server → RabbitMQ/Pub/Sub** |
|---|---|---|---|---|
| Infra nova | nenhuma | serviço gerenciado do Google | nenhuma (roda no worker) | um container Debezium |
| Permissão no banco | só `SELECT` | replicação | replicação | replicação |
| Cada alteração do legado, com hora real | não (agrupa por ciclo) | **sim** | **sim** | **sim** |
| Quem acompanha as versões do MySQL | — | **Google** | vocês | comunidade Debezium |
| Risco principal | granularidade | atraso de lote e custo por volume | manutenção da biblioteca | operar mais um componente |

> **Atualização (ADR-0006 da biblioteca):** decidido manter o Datastream **fora** da biblioteca. Se for preciso cada
> alteração física do legado com a hora real, ela vai para o **BigQuery** (Cloud SQL → Datastream → BigQuery, com
> views), como processo à parte; a reconciliação continua sendo a captura da aplicação. Nenhuma captura pelo binlog
> traz quem nem por quê. O texto abaixo é o desenho original, mantido como registro. [ADR-0006](https://github.com/marraia/marraia-eventsourcing/blob/main/docs/adr/0006-datastream-fora-da-biblioteca.md)

**Google Datastream (desenho original, substituído pelo ADR-0006).** O Datastream lê o binlog do Cloud SQL sem servidor
para vocês manterem e grava as mudanças em arquivos no **Cloud Storage**. Uma notificação de "arquivo novo" vai para o
**Pub/Sub**, e um consumidor nosso lê o arquivo e gera os mesmos eventos "fora do sistema", com a **hora real** de cada
alteração. A reconciliação continua como rede de segurança (por exemplo, uma vez por dia).

> **A confirmar com a documentação atual do Google antes de adotar:** destinos suportados (hoje BigQuery e Cloud Storage,
> não Pub/Sub direto), atraso típico (o Datastream escreve em lotes; depende da configuração de rotação de arquivos),
> custo por volume processado e as flags exigidas no Cloud SQL.

**Leitura do binlog com biblioteca (MySqlCdc).** Testamos contra MySQL 8.4 em Docker: capturou INSERT, UPDATE
(antes e depois de cada coluna) e DELETE, com GTID e nomes das colunas. Mas a versão atual usa `SHOW MASTER STATUS`,
removido no MySQL 8.4 (contornável começando pelo GTID), e entrega ENUM como número e JSON em binário.
É uma biblioteca de um mantenedor só: **por isso não foi adotada**. Uma implementação própria do protocolo de replicação
é possível, mas vira um componente crítico para vocês manterem.

### Checklist para o DBA

**Para o desenho atual (reconciliação):**
- criar as tabelas novas (`payment_streams`, `payment_events`, `event_store_settings`) no banco de `payments`;
- usuário da aplicação: `SELECT, INSERT, UPDATE, DELETE` em `payments` (como hoje), `SELECT, INSERT, UPDATE` em
  `payment_streams` e `event_store_settings`, e **só `SELECT, INSERT` em `payment_events`** (append-only também no banco);
- **nenhuma** trigger, nenhuma mudança na tabela `payments`, nenhuma permissão de replicação.

**Só se adotarem captura pelo binlog (Datastream ou outra):**
- binlog habilitado (no Cloud SQL, vem com backups automáticos + recuperação point-in-time);
- `binlog_format = ROW` e `binlog_row_image = FULL` (padrão do MySQL 8; conferir);
- retenção do binlog suficiente para cobrir uma parada do consumidor (o Google recomenda alguns dias; conferir);
- usuário com `REPLICATION SLAVE`, `REPLICATION CLIENT` e `SELECT`;
- conectividade do Datastream com a instância (IP privado ou lista de IPs).

### O que nunca fazer

```csharp
await mySql.UpdatePaymentAsync(payment);   // 1. funcionou
await mongo.AppendEventAsync(evt);         // 2. caiu a rede → a tabela mudou e o histórico não sabe
```

Gravar em duas bases sem transação comum deixa as duas divergentes **sem ninguém perceber**. Por isso o evento
e a tabela ficam no mesmo MySQL, e tudo o que vem de fora (legado) entra no histórico por um caminho reprocessável.

## 10. Limites desta POC e próximos passos

- **Granularidade do legado.** A reconciliação agrupa alterações do mesmo ciclo e registra a hora da detecção.
  Para cada alteração com hora real: Datastream → BigQuery, fora da aplicação (ADR-0006 da biblioteca).
- **Auditoria de clientes muito grandes.** A auditoria lê todos os eventos do cliente. Acima de muitos milhares,
  vale uma projeção de auditoria (tabela `payment_changes` atualizada a cada evento).
- **Imutabilidade no banco.** Em produção, o usuário da aplicação deve ter só `SELECT`/`INSERT` em `payment_events`.
- **Identidade.** `performedBy` vem do header `X-User-Id`; em produção deve vir do token autenticado.
- **Evolução dos eventos.** Se o formato mudar, usar *upcasting* (a coluna `schema_version` já existe).
- **Integração.** Para avisar outros sistemas (RabbitMQ, Pub/Sub), ler `payment_events` pela coluna `id` (posição global)
  ou usar uma outbox. Fora do escopo desta etapa.
- **LGPD.** Se os eventos tiverem dados pessoais, considerar *crypto-shredding*.

## 11. Mapa do código

| Arquivo | Papel |
|---|---|
| `src/Payments.Domain/Payments/Payment.cs` | agregado: regras, fatos externos (`Import`, `RecordChangeFromOutside`...), `FromHistory`, `ReplayVersions` |
| `src/Payments.Domain/Payments/Events/PaymentEvents.cs` | os eventos (API e fora do sistema) |
| `src/Payments.Domain/Payments/PaymentComparer.cs` | diff campo a campo |
| `src/Payments.Application/Payments/History/PaymentTimeline.cs` | junta replay, diff e metadados (inclusive `source`) em `HistoryEntry` |
| `src/Payments.Application/Payments/Queries/*.cs` | estado atual, excluídos, histórico, comparação, viagem no tempo, auditoria |
| `src/Payments.Application/Payments/Commands/*.cs` | incluir, alterar, excluir, restaurar |
| `src/Payments.Infrastructure/MySql/EventStoreSchema.cs` | DDL das tabelas novas |
| `src/Payments.Infrastructure/EventStore/MySqlEventStore.cs` | append com concorrência otimista e leitura de streams |
| `src/Payments.Infrastructure/Payments/MySqlPaymentRepository.cs` | **evento + tabela `payments` na mesma transação** |
| `src/Payments.Infrastructure/Payments/PaymentsTable.cs` | acesso à tabela legada, `row_hash`, imagem da linha e recriação |
| `src/Payments.Infrastructure/Payments/MySqlPaymentQueries.cs` | estado atual lido da tabela `payments` |
| `src/Payments.Infrastructure/Legacy/LegacySynchronizer.cs` | compara linha real × event store e registra o que veio de fora |
| `src/Payments.Infrastructure/Legacy/ReconciliationChangeCapture.cs` | reconciliação periódica (implementação de `ILegacyChangeCapture`) |
| `src/Payments.Infrastructure/Legacy/BaselineImporter.cs` | carga inicial (`PaymentImported`) |
| `docker/mysql/init/01-legacy-payments.sql` | simula a tabela legada |

## Glossário

- **Evento:** fato que já aconteceu, imutável (ex.: `PaymentAmended`).
- **Stream:** sequência de eventos de uma entidade; aqui, um por pagamento.
- **Versão:** posição do evento no stream (1, 2, 3...); também é a "versão" do pagamento.
- **Agregado:** objeto que aplica as regras de negócio e gera eventos (`Payment`).
- **Reidratar:** reconstruir o estado aplicando os eventos em ordem.
- **Snapshot:** aqui, a fotografia do estado numa versão (`PaymentSnapshot`).
- **Event store:** banco append-only de eventos (aqui, a tabela `payment_events` do MySQL).
- **Concorrência otimista:** detectar, na gravação, que outra operação mudou o stream desde a leitura.
- **Projeção inline:** estado de leitura atualizado na mesma transação do evento (aqui, a tabela `payments`).
- **Reconciliação:** comparação periódica entre a tabela e o event store para registrar o que mudou por fora.
- **Impressão digital (`row_hash`):** MD5 das colunas do domínio, usado para detectar mudanças feitas fora da API.
- **Datastream:** serviço do Google Cloud que lê o binlog do Cloud SQL e entrega as mudanças em arquivos.
- **Outbox transacional:** tabela gravada na mesma transação do dado, para publicar eventos sem "dual write".
- **CDC (Change Data Capture):** captura das alterações de um banco pelo log dele (no MySQL, o binlog).
