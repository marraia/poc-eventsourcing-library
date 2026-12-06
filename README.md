# POC — Pagamentos com Event Sourcing (.NET 10 + MySQL)

> **Esta POC é o primeiro sistema a usar a biblioteca [Marraia.EventSourcing](https://github.com/marraia/marraia-eventsourcing)**,
> nos **dois modos**: **Histórico de eventos** (estilo B) para as tabelas que já existem (`payments`, `invoices`) e
> **Event Sourcing puro** para uma entidade nova (pedidos). Ela começou como cópia da branch `feature/mysql-read-model` de
> [poc-eventsourcing](https://github.com/marraia/poc-eventsourcing), que continua intocada como referência.
> O event store, a reconciliação e o histórico que eram código próprio daqui foram substituídos pela biblioteca.

API para incluir, alterar e excluir pagamentos, guardando **tudo** o que aconteceu com cada um.

- A tabela **`payments` do MySQL continua sendo a base principal**, com a **mesma estrutura** (sem coluna de versão)
  e **DELETE físico**, porque vários processos dependem dela.
- O acesso a dados é o **de sempre**: Dapper + **`Marraia.MySql`** (`IUnitOfWork`), como nas aplicações existentes.
- Em cada comando, o handler grava a tabela **e chama `RecordAsync`** da biblioteca, **na mesma transação** do `IUnitOfWork`.
  O evento vai para tabelas novas do mesmo MySQL (`es_events`, `es_streams`...), com o estado da linha depois da mudança.
- O que processos legados gravam direto na tabela também entra no histórico (**reconciliação** da biblioteca, a cada 10s).
- Histórico, viagem no tempo, comparação entre versões, auditoria e excluídos vêm prontos da biblioteca.
- **Pedidos** mostram o outro modo, o **Event Sourcing puro**: não há tabela com o estado, o pedido é reconstruído a
  partir dos eventos (agregado `Order` + `IAggregateRepository`), e a lista vem de uma projeção (`orders_read`)
  atualizada na mesma transação e reconstruível. Comparação dos dois modos: seção 7.2 do guia.

Como a POC usa a biblioteca, passo a passo: [`docs/usando-a-biblioteca.md`](docs/usando-a-biblioteca.md)
(ou [`.html`](docs/usando-a-biblioteca.html)).

## Como rodar

### Tudo no Docker (recomendado)

Pré-requisitos: Docker e git. A biblioteca vem do NuGet.org (pacotes `Marraia.EventSourcing.*`, versão `0.1.0-alpha.1`):

```bash
git clone https://github.com/marraia/poc-eventsourcing-library.git
cd poc-eventsourcing-library
docker compose up -d --build
```

Para atualizar a biblioteca, troque a versão dos pacotes `Marraia.EventSourcing.*` nos `.csproj` (todos andam juntos, com a mesma versão).

Sobem **dois exemplos independentes** da mesma aplicação. Cada um tem a **sua API, o seu frontend e os seus bancos**;
nada é compartilhado. O código é o mesmo: muda só a configuração `EventStore:Mode`, que decide onde o histórico fica.

| | **Exemplo 1: histórico no mesmo banco** (padrão) | **Exemplo 2: histórico em outro banco** (outbox) |
|---|---|---|
| Frontend | http://localhost:5174 | http://localhost:5175 |
| API (Scalar) | http://localhost:5098/scalar | http://localhost:5099/scalar |
| Banco principal | `es-mesmo-banco-mysql`, `localhost:13307` | `es-outro-banco-mysql`, `localhost:13308` |
| Tabelas no banco principal | `payments`, `es_streams`, `es_events`, `es_settings`, `es_schema_history` | `payments`, `es_streams`, **`es_outbox`**, `es_settings`, `es_schema_history` |
| Banco do histórico | o próprio banco principal | **`es-outro-banco-eventstore`, `localhost:13309`**: só `es_events` e `es_schema_history` |
| `EventStore:Mode` | `SameDatabase` | `SeparateDatabase` + `ConnectionStrings:EventStore` |

Bancos: `payments` (usuário `payments`, senha `payments`) nas portas 13307 e 13308; `eventstore` (usuário `eventstore`,
senha `eventstore`) na 13309. Cada banco tem **só as tabelas que o papel dele exige**. Por que cada uma está lá,
strings de conexão e consultas úteis:
[docs/usando-a-biblioteca.md, seção 10](docs/usando-a-biblioteca.md#10-os-dois-exemplos-e-os-bancos-de-cada-um).

Para subir só um exemplo: `docker compose up -d --build mesmo-banco-web` ou `docker compose up -d --build outro-banco-web`.

No topo da tela, a etiqueta **Eventos:** mostra em qual banco os eventos estão e, no exemplo 2, quantos ainda estão na
outbox. As portas são diferentes das da POC original, para as duas poderem rodar ao mesmo tempo.

**Para ver a outbox em ação (porta 5175):** `docker stop es-outro-banco-eventstore`, faça alterações na tela (gravam
normalmente; a etiqueta mostra os eventos esperando na outbox; o histórico fica indisponível),
`docker start es-outro-banco-eventstore` (em poucos segundos a outbox esvazia e o histórico volta completo).

Para parar: `docker compose down`. Para apagar também os dados: `docker compose down -v`.

Na primeira subida, cada banco principal roda [`docker/mysql/init/01-legacy-payments.sql`](docker/mysql/init/01-legacy-payments.sql),
que cria a tabela `payments` **simulando a tabela legada** (com 4 pagamentos do cliente `22222222-...`).
Na subida da API, a biblioteca cria as tabelas `es_*` e faz a **carga inicial**: cada linha existente vira um evento `es-row-imported`.

No Docker, o frontend é servido por um **nginx**, que repassa `/api/*` para o container da API,
fazendo o mesmo papel do proxy do Vite.

### Problemas comuns no `docker compose up`

| Sintoma | Causa provável | Solução |
|---|---|---|
| `NU1301: Unable to load the service index for source https://api.nuget.org/...` ou timeout no `dotnet restore` | o container não chega ao nuget.org: proxy corporativo, DNS, VPN ou IPv6 | **Proxy:** configure em Docker Desktop → *Settings → Resources → Proxies*; o Docker repassa ao build. **DNS:** adicione `"dns": ["8.8.8.8", "1.1.1.1"]` em *Settings → Docker Engine* e reinicie o Docker. Teste com `docker run --rm mcr.microsoft.com/dotnet/sdk:10.0 curl -sI https://api.nuget.org/v3/index.json` |
| `UntrustedRoot` / `The SSL connection could not be established` no `dotnet restore` ou no `npm ci` | a rede ou o antivírus inspeciona o HTTPS (Zscaler, Fortinet, proxy corporativo, Kaspersky, Avast...) e o container não confia no certificado | rode `powershell -ExecutionPolicy Bypass -File scripts\export-certificate.ps1` e depois `docker compose build --no-cache`. Detalhes em [`certs/README.md`](certs/README.md) |
| `no matching manifest for windows/amd64` | Docker Desktop no modo *Windows containers* | clique com o botão direito no ícone do Docker → *Switch to Linux containers* |
| `Additional property name is not allowed` | Compose v1 antigo (`docker-compose` com hífen) | use o Compose v2: `docker compose` (com espaço), que já vem com o Docker Desktop atual |
| `port is already allocated` (5174, 5175, 5098, 5099, 13307, 13308 ou 13309) | outra aplicação usando a porta | pare a aplicação ou mude a porta da esquerda em `docker-compose.yml` (ex.: `"5175:80"`) |
| `COPY failed: ... src/Payments.Domain/...: not found` | build rodado de dentro de `src/Payments.Api` | rode `docker compose up -d --build` **na raiz do repositório** |

> Nos logs do build aparecem caminhos como `/source/src/Payments.Domain/...`. Isso é esperado:
> `/source` é a pasta de trabalho dentro do container e `src/` é a pasta do repositório.

### Desenvolvimento local (hot reload)

Pré-requisitos: Docker, .NET 10 SDK e Node 20+.

```bash
docker compose up -d mesmo-banco-mysql                        # só o banco do exemplo 1
dotnet run --project src/Payments.Api --launch-profile http   # API em http://localhost:5098

cd src/Payments.Web
npm install                                                   # só na primeira vez
npm run dev                                                   # Frontend em http://localhost:5174
```

Se os containers do exemplo 1 estiverem rodando, pare-os antes (`docker compose stop mesmo-banco-api mesmo-banco-web`), porque usam as mesmas portas.

Para o exemplo 2 fora do Docker: `docker compose up -d outro-banco-mysql outro-banco-eventstore` e `dotnet run --project src/Payments.Api --launch-profile http-outro-banco` (API em http://localhost:5099; o `npm run dev` aponta para a 5098, então teste o exemplo 2 pelo Scalar ou troque o `target` em `vite.config.ts`).

- No modo local, o frontend chama a API pelo proxy do Vite (`/api/*` → `:5098`), sem CORS.
- UI da API (Scalar): http://localhost:5098/scalar
- Exemplos de chamadas: [`Payments.http`](Payments.http)
- **Planejamento da biblioteca `Marraia.EventSourcing`** (genérica, modos "tabela existente" e "do zero"): [`docs/planejamento-biblioteca.md`](docs/planejamento-biblioteca.md) (ou [`.html`](docs/planejamento-biblioteca.html))
- **Como o Event Sourcing funciona aqui:** [`docs/event-sourcing.md`](docs/event-sourcing.md) (ou abra [`docs/event-sourcing.html`](docs/event-sourcing.html) no navegador)
- Testes: `dotnet test`
- Testes de integração (`tests/Payments.IntegrationTests`) sobem um MySQL 8.4 real com Testcontainers: precisam do Docker rodando
- Para olhar os bancos (DBeaver, Workbench, `mysql`): strings de conexão, o que é cada banco e consultas úteis em [docs/usando-a-biblioteca.md, seção 10](docs/usando-a-biblioteca.md#10-os-dois-exemplos-e-os-bancos-de-cada-um)

O header `X-User-Id` identifica quem fez a operação. Na POC é um header; em produção viria do token.

## Frontend: o que dá para emular

| Recurso na tela | O que demonstra | Endpoint |
|---|---|---|
| Seletor **"Agindo como"** (maria, joao, ana) | quem fez cada operação (`metadata.performedBy`) | header `X-User-Id` |
| **Gerar cenário de exemplo** | cria um cliente novo com 4 pagamentos, 3 alterações, 2 exclusões e 1 restauração, feitas por usuários diferentes | vários comandos |
| **+ Novo / Alterar / Excluir / Restaurar** | cada ação grava o evento **e** muda a tabela `payments` na mesma transação; excluir faz `DELETE` físico e restaurar recria a linha a partir do histórico | `POST`, `PUT`, `/delete`, `/restore` |
| **Mostrar excluídos** | pagamentos que não existem mais na tabela, reconstruídos do event store | `/payments/deleted` |
| **Simular processo legado** (`UPDATE`, `DELETE`, `INSERT` direto) | SQL direto na tabela, sem evento. A tabela muda na hora; o histórico registra em até 10s (ou em **Reconciliar agora**), marcado **fora do sistema** | `/admin/legacy/simulate/*`, `/admin/legacy/reconcile` |
| **Simular alteração concorrente** (no formulário de alteração) | outro usuário grava antes de você; ao salvar, a API responde **409** e oferece recarregar a versão atual | `expectedVersion` |
| Aba **Histórico** | cada versão com o diff `de → para`, autor, data e motivo | `/history` |
| Aba **Viagem no tempo** | um controle deslizante mostra o estado exato em qualquer versão | `?version=N` |
| Aba **Comparar versões** | diff entre duas versões quaisquer, com os campos alterados destacados | `/compare` |
| Aba **Eventos brutos** | as linhas da tabela `es_events` (da biblioteca): evento, metadados e cópia da linha | `/events` |
| Página **Faturas** | segunda tabela no mesmo event store (`invoices`, chave `BIGINT AUTO_INCREMENT`): emitir, alterar, pagar, cancelar, excluir e restaurar com o mesmo id, com histórico | `/customers/{id}/invoices`, `/invoices/{id}/*` |
| Página **Pedidos ES** | modo **Event Sourcing puro**: criar pedido, adicionar/remover itens, enviar, cancelar, excluir e restaurar (eventos); "Estado na versão" reconstrói o pedido reaplicando os eventos; JSON de cada evento; reconstruir a projeção `orders_read` | `/customers/{id}/orders`, `/orders/{id}/*`, `/admin/projections/orders/rebuild` |
| Página **Auditoria do cliente** | tudo o que aconteceu com os pagamentos do cliente (inclusive fora do sistema), com resumo e filtros | `/payments/audit` |

### Organização do frontend (React 19 + TypeScript + Vite, sem outras dependências)

```
src/Payments.Web/src/
  api/          contratos (types.ts), fetch com ProblemDetails (client.ts) e cliente tipado (paymentsApi.ts)
  app/          App, Header, sessão (usuário/cliente/cliente HTTP) e toasts
  components/   peças reutilizáveis: Modal, badges, lista de mudanças, feedback
  features/
    payments/   lista, detalhe, abas (histórico, viagem no tempo, comparação, eventos), diálogos, cenário
    legacy/     simulação de processo legado e botão de reconciliação (demo)
    audit/      trilha de auditoria do cliente
  lib/          formatação pt-BR e hook useAsync
```

Padrões que valem levar para o projeto real:
- **Comandos e consultas separados também no front.** Depois de um comando, `notifyDataChanged()` faz as consultas recarregarem.
- **`expectedVersion` sempre enviado** com a versão que o usuário estava vendo, e tratamento do 409 com "recarregar a versão atual".
- **Erros da API tipados** (`ApiError`, a partir do ProblemDetails), com mensagem de negócio exibida ao usuário.
- **Exibição do diff baseada em metadados de campo** (`FIELD_LABELS`, `formatFieldValue`). Para um campo novo no diff, basta acrescentar um rótulo.

## Arquitetura (Clean Architecture)

Cada camada referencia só o pacote da biblioteca de que precisa; o resto vem como dependência:
`Payments.Domain` → `Marraia.EventSourcing.Abstractions` (sem banco nem ASP.NET Core), `Payments.Application` →
`Marraia.EventSourcing`, `Payments.Infrastructure` → `Marraia.EventSourcing.MarraiaMySql`, `Payments.Api` →
`Marraia.EventSourcing.AspNetCore`.

```
src/
  Payments.Domain          Eventos de domínio ([EventType]), PaymentDetails, PaymentRules (regras de negócio)
  Payments.Application     Casos de uso: grava a tabela + RecordAsync na mesma transação; consultas sobre o
                           histórico da biblioteca (IEventHistory) mapeadas para os contratos da API
  Payments.Infrastructure  Marraia.MySql (IUnitOfWork, Dapper): a tabela payments; registro da biblioteca
                           (AddEventSourcing + UseMarraiaMySql + AddEventJournal)
  Payments.Api             Minimal API, ProblemDetails, autor do evento pelo header X-User-Id
  Payments.Web             Frontend React + TypeScript para emular os cenários (sem mudanças)
tests/
  Payments.Tests             Regras de negócio
  Payments.IntegrationTests  MySQL 8.4 real (Testcontainers) + biblioteca: transação única, DELETE físico,
                             restauração, legado (UPDATE/DELETE/INSERT direto), conflito e carga inicial
```

```mermaid
flowchart LR
    C[Cliente] -->|POST / PUT / delete / restore| H[Command handler]
    subgraph TX[Uma transação do IUnitOfWork - Marraia.MySql]
        H -->|INSERT / UPDATE / DELETE físico - Dapper| P[(payments - tabela existente)]
        H -->|RecordAsync| J[Marraia.EventSourcing]
        J -->|evento + cópia da linha| EV[(es_events)]
        J -->|versão + impressão digital| S[(es_streams)]
    end
    L[Processos legados] -->|SQL direto| P
    W[Reconciliação da biblioteca a cada 10s] -->|compara impressão digital| P
    W -->|evento fora do sistema| EV
    P -->|estado atual| Q1[Listagens / processos existentes]
    EV -->|IEventHistory| Q2[Histórico / diff / auditoria / excluídos]
```

## O código de um comando (estilo B)

```csharp
// Payments.Application/Payments/Commands/AmendPayment.cs (resumido)
var version = await journal.SyncAsync(id, ct);           // registra antes o que o legado mudou (transação própria)

using var transaction = unitOfWork.Begin();              // IUnitOfWork do Marraia.MySql
var current = await payments.GetAsync(id, ct);           // seu repositório Dapper, como hoje
if (expectedVersion is { } v && v != version) throw new ConcurrencyException(...);   // 409
PaymentRules.EnsureChanged(current.Details, requested);  // regra de negócio continua no sistema
await payments.UpdateAsync(id, requested, ct);           // UPDATE payments ...
await journal.RecordAsync(id, new PaymentAmended(reason), version, ct);   // evento na MESMA transação
transaction.Commit();                                    // tabela e evento juntos, ou nenhum
```

Na exclusão, `RecordAsync` vem **antes** do `DELETE` (a biblioteca precisa ler a linha para guardar a cópia).
Na restauração, `RestoreRowAsync` recria a linha a partir dessa cópia.

## Eventos

Eventos do domínio (em `Payments.Domain/Payments/Events/PaymentEvents.cs`). Eles **não repetem os dados**:
a biblioteca lê a linha da tabela e guarda o estado depois da mudança.

| Evento (nome gravado) | Quando | Dados |
|---|---|---|
| `payment-registered` | inclusão | — |
| `payment-amended` | alteração | motivo (opcional) |
| `payment-deleted` | exclusão | motivo (obrigatório) |
| `payment-restored` | desfazer exclusão | motivo (opcional) |

Eventos internos da biblioteca, para o que acontece fora do sistema:

| Evento | Quando | Origem |
|---|---|---|
| `es-row-imported` | carga inicial (a linha já existia) | `import` |
| `es-row-registered-externally` | o legado incluiu direto na tabela | `legacy` |
| `es-row-changed-externally` | o legado alterou direto na tabela | `legacy` |
| `es-row-deleted-externally` | o legado apagou direto da tabela | `legacy` |

Cada evento tem metadados (`occurredAt`, `performedBy`, `correlationId`, `source`) e a **cópia completa da linha**
(todas as colunas, inclusive as que só o legado usa, como `cost_center`), que é o que permite restaurar um excluído idêntico.

**Excluir apaga a linha de `payments` (DELETE físico), mas não apaga nada do histórico.**

## Endpoints

| Método | Rota | O que faz |
|---|---|---|
| POST | `/customers/{customerId}/payments` | inclui um pagamento |
| GET | `/customers/{customerId}/payments?includeDeleted=` | estado atual, lido da tabela `payments` (excluídos vêm do histórico) |
| GET | `/customers/{customerId}/payments/deleted` | excluídos, com quem excluiu, quando e por quê |
| GET | `/customers/{customerId}/payments/audit?from=&to=&changeType=` | **tudo o que o cliente fez**, em ordem cronológica, com o diff de cada operação e um resumo |
| GET | `/payments/{id}?version=` | estado atual ou numa versão passada |
| PUT | `/payments/{id}` | altera |
| POST | `/payments/{id}/delete` | exclui: evento + `DELETE` físico na tabela |
| POST | `/payments/{id}/restore` | restaura: evento + recria a linha a partir do histórico |
| GET | `/payments/{id}/history` | cada versão: tipo, quem, quando, motivo e campos alterados (de → para) |
| GET | `/payments/{id}/compare?from=&to=` | diff entre duas versões quaisquer |
| GET | `/payments/{id}/events` | eventos brutos, como gravados em `es_events` (`position` 0 = ainda na outbox) |
| GET | `/event-store/status` | onde estão os eventos (mesmo banco ou outro) e quantos estão na outbox |
| GET/POST | `/customers/{customerId}/invoices` | lista (excluídas vêm do histórico) e emite faturas |
| PUT/POST | `/invoices/{id}`, `/invoices/{id}/pay`, `/cancel`, `/delete`, `/restore` | comandos da fatura |
| GET | `/invoices/{id}/history` | histórico da fatura com o diff de cada versão |
| GET/POST | `/customers/{customerId}/orders` | pedidos (Event Sourcing): lista da projeção `orders_read` + excluídos do histórico; cria pedido |
| GET | `/orders/{id}?version=N` | o pedido reconstruído dos eventos (na versão N, se informada) |
| POST | `/orders/{id}/items`, `/items/remove`, `/ship`, `/cancel`, `/delete`, `/restore` | comandos do pedido (cada um vira evento) |
| GET | `/orders/{id}/history` | histórico do pedido com o diff de cada versão e o evento gravado |
| POST | `/admin/projections/orders/rebuild` | reescreve a projeção `orders_read` a partir dos eventos |
| POST | `/admin/legacy/reconcile` | roda a reconciliação agora, em todas as tabelas (o worker da biblioteca roda sozinho a cada 10s) |
| POST | `/admin/legacy/import-baseline` | carga inicial (idempotente; também roda na subida da API) |
| POST | `/admin/legacy/simulate/...` | **só em Development:** SQL direto na tabela, como um processo legado |

## Decisões de design

- **Histórico de eventos, não Event Sourcing estrito.** A tabela `payments` é a fonte da verdade do estado; os eventos são
  a fonte da verdade do histórico. É a troca consciente para não mudar uma tabela da qual vários processos dependem.
- **Tabela e evento na mesma transação** (`UseMarraiaMySql`): ou grava os dois, ou nenhum. Sem *dual write*.
- **Onde fica o event store é configuração** (`EventStore:Mode`): no mesmo banco (padrão) ou em outro banco
  (`UseSeparateMySqlEventLog`), com outbox na mesma transação e entrega em ~1 s. O código dos comandos e das consultas
  não muda. Ver [ADR-0002 da biblioteca](https://github.com/marraia/marraia-eventsourcing/blob/main/docs/adr/0002-eventos-no-mesmo-banco-ou-em-outro.md).
- **A API nunca sobrescreve o legado sem registrar.** `SyncAsync` antes de cada comando registra a mudança do legado,
  numa transação própria (fica no histórico mesmo se o comando der 409). Quem estava na versão antiga recebe 409.
- **Concorrência otimista sem coluna de versão em `payments`:** a versão fica em `es_streams`.
- **Regras de negócio no sistema** (`PaymentRules`, `PaymentDetails`); a biblioteca só registra.
- **Diff calculado na leitura**, pela biblioteca, a partir do estado guardado em cada evento: compara quaisquer duas versões.
  Propriedades calculadas (como `PaymentState.Details`) ficam fora do diff.
- **Nomes de evento estáveis** (`[EventType("payment-amended")]`): renomear a classe C# não quebra eventos gravados.
- **Alteração sem mudança real é rejeitada (422)**, para não poluir o histórico.
- **Erros** seguem ProblemDetails: 422 regra de negócio, 404 não encontrado, 409 conflito (`ConcurrencyException` da biblioteca).

## Próximos passos para produção

- **Detalhe físico do legado em produção:** se for preciso cada alteração com a hora real, Cloud SQL → Google Datastream → BigQuery, como processo à parte, fora da biblioteca ([ADR-0006](https://github.com/marraia/marraia-eventsourcing/blob/main/docs/adr/0006-datastream-fora-da-biblioteca.md)). A reconciliação continua sendo a captura da biblioteca.
- **Schema por GMUD:** trocar `SchemaMode.Auto` por `Validate` e aplicar o script gerado por `MySqlEventStoreSchema.GenerateScript()`.
- **Permissões:** o usuário da aplicação com só `INSERT`/`SELECT` em `es_events` (append-only também no banco).
- **Projeção de auditoria** se um cliente tiver muitos milhares de eventos (hoje a auditoria lê todos os eventos do cliente).
- **Outbox / RabbitMQ** para avisar outros sistemas sobre alterações (fora do escopo desta etapa).
- **Autenticação**: tirar `performedBy` do token, e não de um header.
- **Upcasting/versionamento** de eventos quando o schema evoluir (`schema_version` já existe na tabela).
- **LGPD**: crypto-shredding para dados pessoais nos eventos, se houver.

## Licença

[MIT](LICENSE)
