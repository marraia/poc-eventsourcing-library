# POC — Pagamentos com Event Sourcing (.NET 10 + MySQL)

> **Este repositório é a POC que consome a biblioteca [Marraia.EventSourcing](https://github.com/marraia/marraia-eventsourcing).**
> Ele começou como cópia da branch `feature/mysql-read-model` de [poc-eventsourcing](https://github.com/marraia/poc-eventsourcing),
> que continua intocada como referência. Durante o MVP da biblioteca, a infraestrutura própria daqui (event store, repositório,
> reconciliação, histórico) será substituída pelos pacotes `Marraia.EventSourcing.*`, no modo **Histórico de eventos**,
> e uma entidade nova será adicionada no modo **Event Sourcing**.

API para incluir, alterar e excluir pagamentos, guardando **tudo** o que aconteceu com cada um.
Cada operação vira um **evento imutável** num event store; o estado atual, o histórico, a "viagem no tempo"
e a comparação entre versões são derivados desses eventos.

> **Branch `feature/mysql-read-model`: o cenário da aplicação real.**
> A tabela **`payments` do MySQL continua sendo a base principal**, com a **mesma estrutura** (sem coluna de versão)
> e **DELETE físico**, porque vários processos dependem dela. O histórico vem de um **event store em tabelas novas
> do mesmo MySQL** (`payment_events` + `payment_streams`), gravado **na mesma transação** que atualiza `payments`.
> O que processos legados gravam direto na tabela também entra no histórico, por **reconciliação**.
> Decisão, alternativas (MongoDB, CDC, Google Datastream) e checklist para o DBA:
> [seção 9 da documentação](docs/event-sourcing.md#9-na-aplicação-real-payments-no-mysql-histórico-no-event-store).
>
> A branch `main` mantém a versão anterior, com o event store no MongoDB.

## Como rodar

### Tudo no Docker (recomendado)

Pré-requisito: apenas Docker.

```bash
docker compose up -d --build
```

| Serviço | Endereço |
|---|---|
| Frontend | http://localhost:5173 |
| API (Scalar) | http://localhost:5097/scalar |
| MySQL | `localhost:13306`, banco `payments`, usuário `payments` / senha `payments` |

Para parar: `docker compose down`. Para apagar também os dados: `docker compose down -v`.

Na primeira subida, o MySQL roda [`docker/mysql/init/01-legacy-payments.sql`](docker/mysql/init/01-legacy-payments.sql),
que cria a tabela `payments` **simulando a tabela legada** (com 4 pagamentos do cliente `22222222-...`).
A API cria as tabelas do event store e faz a **carga inicial**: cada linha existente vira um evento `PaymentImported`.

No Docker, o frontend é servido por um **nginx**, que repassa `/api/*` para o container da API,
fazendo o mesmo papel do proxy do Vite.

### Problemas comuns no `docker compose up`

| Sintoma | Causa provável | Solução |
|---|---|---|
| `NU1301: Unable to load the service index for source https://api.nuget.org/...` ou timeout no `dotnet restore` | o container não chega ao nuget.org: proxy corporativo, DNS, VPN ou IPv6 | **Proxy:** configure em Docker Desktop → *Settings → Resources → Proxies*; o Docker repassa ao build. **DNS:** adicione `"dns": ["8.8.8.8", "1.1.1.1"]` em *Settings → Docker Engine* e reinicie o Docker. Teste com `docker run --rm mcr.microsoft.com/dotnet/sdk:10.0 curl -sI https://api.nuget.org/v3/index.json` |
| `UntrustedRoot` / `The SSL connection could not be established` no `dotnet restore` ou no `npm ci` | a rede ou o antivírus inspeciona o HTTPS (Zscaler, Fortinet, proxy corporativo, Kaspersky, Avast...) e o container não confia no certificado | rode `powershell -ExecutionPolicy Bypass -File scripts\export-certificate.ps1` e depois `docker compose build --no-cache`. Detalhes em [`certs/README.md`](certs/README.md) |
| `no matching manifest for windows/amd64` | Docker Desktop no modo *Windows containers* | clique com o botão direito no ícone do Docker → *Switch to Linux containers* |
| `Additional property name is not allowed` | Compose v1 antigo (`docker-compose` com hífen) | use o Compose v2: `docker compose` (com espaço), que já vem com o Docker Desktop atual |
| `port is already allocated` (5173, 5097 ou 13306) | outra aplicação usando a porta | pare a aplicação ou mude a porta da esquerda em `docker-compose.yml` (ex.: `"5174:80"`) |
| `COPY failed: ... src/Payments.Domain/...: not found` | build rodado de dentro de `src/Payments.Api` | rode `docker compose up -d --build` **na raiz do repositório** |

> Nos logs do build aparecem caminhos como `/source/src/Payments.Domain/...`. Isso é esperado:
> `/source` é a pasta de trabalho dentro do container e `src/` é a pasta do repositório.

### Desenvolvimento local (hot reload)

Pré-requisitos: Docker, .NET 10 SDK e Node 20+.

```bash
docker compose up -d mysql                                    # só o banco
dotnet run --project src/Payments.Api --launch-profile http   # API em http://localhost:5097

cd src/Payments.Web
npm install                                                   # só na primeira vez
npm run dev                                                   # Frontend em http://localhost:5173
```

Se os containers `api` e `web` estiverem rodando, pare-os antes (`docker compose stop api web`), porque usam as mesmas portas.

- No modo local, o frontend chama a API pelo proxy do Vite (`/api/*` → `:5097`), sem CORS.
- UI da API (Scalar): http://localhost:5097/scalar
- Exemplos de chamadas: [`Payments.http`](Payments.http)
- **Planejamento da biblioteca `Marraia.EventSourcing`** (genérica, modos "tabela existente" e "do zero"): [`docs/planejamento-biblioteca.md`](docs/planejamento-biblioteca.md) (ou [`.html`](docs/planejamento-biblioteca.html))
- **Como o Event Sourcing funciona aqui:** [`docs/event-sourcing.md`](docs/event-sourcing.md) (ou abra [`docs/event-sourcing.html`](docs/event-sourcing.html) no navegador)
- Testes: `dotnet test`
- Testes de integração (`tests/Payments.IntegrationTests`) sobem um MySQL 8.4 real com Testcontainers: precisam do Docker rodando
- Para olhar o banco (DBeaver, Workbench, `mysql`): `localhost:13306`, banco `payments`, tabelas `payments`, `payment_events`, `payment_streams`

O header `X-User-Id` identifica quem fez a operação. Na POC é um header; em produção viria do token.

## Frontend: o que dá para emular

| Recurso na tela | O que demonstra | Endpoint |
|---|---|---|
| Seletor **"Agindo como"** (maria, joao, ana) | quem fez cada operação (`metadata.performedBy`) | header `X-User-Id` |
| **Gerar cenário de exemplo** | cria um cliente novo com 4 pagamentos, 3 alterações, 2 exclusões e 1 restauração, feitas por usuários diferentes | vários comandos |
| **+ Novo / Alterar / Excluir / Restaurar** | cada ação grava o evento **e** muda a tabela `payments` na mesma transação; excluir faz `DELETE` físico e restaurar recria a linha a partir do event store | `POST`, `PUT`, `/delete`, `/restore` |
| **Mostrar excluídos** | pagamentos que não existem mais na tabela, reconstruídos do event store | `/payments/deleted` |
| **Simular processo legado** (`UPDATE`, `DELETE`, `INSERT` direto) | SQL direto na tabela, sem evento. A tabela muda na hora; o histórico registra em até 10s (ou em **Reconciliar agora**), marcado **fora do sistema** | `/admin/legacy/simulate/*`, `/admin/legacy/reconcile` |
| **Simular alteração concorrente** (no formulário de alteração) | outro usuário grava antes de você; ao salvar, a API responde **409** e oferece recarregar a versão atual | `expectedVersion` |
| Aba **Histórico** | cada versão com o diff `de → para`, autor, data e motivo | `/history` |
| Aba **Viagem no tempo** | um controle deslizante mostra o estado exato em qualquer versão | `?version=N` |
| Aba **Comparar versões** | diff entre duas versões quaisquer, com os campos alterados destacados | `/compare` |
| Aba **Eventos brutos** | as linhas da tabela `payment_events`: a fonte da verdade do histórico | `/events` |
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

```
src/
  Payments.Domain          Agregado Payment, eventos, value objects, PaymentComparer (sem dependências)
  Payments.Application     Casos de uso (1 classe por comando/consulta), PaymentTimeline, portas (IEventStore,
                           IPaymentRepository, IPaymentQueries, ILegacyChangeCapture, IBaselineImporter)
  Payments.Infrastructure  MySQL: event store, repositório (evento + tabela payments na mesma transação),
                           consultas do estado atual, reconciliação do legado, carga inicial
  Payments.Api             Minimal API, ProblemDetails, contexto do usuário
  Payments.Web             Frontend React + TypeScript para emular os cenários
tests/
  Payments.Tests             Domínio (Given/When/Then), comparação e fluxos com event store em memória
  Payments.IntegrationTests  MySQL 8.4 real (Testcontainers): transação única, DELETE físico, restauração,
                             legado (UPDATE/DELETE/INSERT direto), conflito e rollback
```

As dependências apontam para dentro: `Api → Application/Infrastructure → Domain`.

```mermaid
flowchart LR
    C[Cliente] -->|POST / PUT / delete / restore| H[Command handler]
    H --> R[Repositório MySQL]
    subgraph TX[Uma transação MySQL]
        R -->|INSERT| EV[(payment_events)]
        R -->|INSERT / UPDATE / DELETE físico| P[(payments - tabela legada)]
        R -->|versão + hash da linha| S[(payment_streams)]
    end
    L[Processos legados] -->|SQL direto| P
    W[Reconciliação a cada 10s] -->|compara hash| P
    W -->|evento fora do sistema| EV
    P -->|estado atual| Q1[Listagens / processos existentes]
    EV -->|replay + PaymentComparer| Q2[Histórico / diff / auditoria / excluídos]
```

## Eventos

| Evento | Quando | Dados |
|---|---|---|
| `PaymentRegistered` | inclusão | valor, moeda, data, método, descrição |
| `PaymentAmended` | alteração | novos valores + motivo (opcional) |
| `PaymentDeleted` | exclusão | motivo (obrigatório) |
| `PaymentRestored` | desfazer exclusão | motivo (opcional) |
| `PaymentImported` | carga inicial (a linha já existia em `payments`) | os dados encontrados |
| `PaymentRegisteredOutsideApi` | o legado incluiu direto na tabela | os dados encontrados |
| `PaymentChangedOutsideApi` | o legado alterou direto na tabela | os valores encontrados |
| `PaymentDeletedOutsideApi` | o legado apagou direto da tabela | — |

Cada evento é gravado com metadados: `occurredAt`, `performedBy`, `correlationId` e `source` (`api`, `import` ou `legacy`).
Também guarda a **imagem completa da linha** (`row_image`, todas as colunas, inclusive as que só o legado usa),
que é o que permite restaurar um excluído com a linha idêntica.

**Excluir apaga a linha de `payments` (DELETE físico), mas não apaga nada do histórico.**

## Endpoints

| Método | Rota | O que faz |
|---|---|---|
| POST | `/customers/{customerId}/payments` | inclui um pagamento |
| GET | `/customers/{customerId}/payments?includeDeleted=` | estado atual, lido da tabela `payments` (excluídos vêm do event store) |
| GET | `/customers/{customerId}/payments/deleted` | excluídos, com quem excluiu, quando e por quê |
| GET | `/customers/{customerId}/payments/audit?from=&to=&changeType=` | **tudo o que o cliente fez**, em ordem cronológica, com o diff de cada operação e um resumo |
| GET | `/payments/{id}?version=` | estado atual ou numa versão passada |
| PUT | `/payments/{id}` | altera |
| POST | `/payments/{id}/delete` | exclui: evento + `DELETE` físico na tabela |
| POST | `/payments/{id}/restore` | restaura: evento + recria a linha a partir do event store |
| GET | `/payments/{id}/history` | cada versão: tipo, quem, quando, motivo e campos alterados (de → para) |
| GET | `/payments/{id}/compare?from=&to=` | diff entre duas versões quaisquer |
| GET | `/payments/{id}/events` | eventos brutos do stream, como gravados no event store |
| POST | `/admin/legacy/reconcile` | roda a reconciliação agora (o worker roda sozinho a cada 10s) |
| POST | `/admin/legacy/import-baseline` | carga inicial (idempotente; também roda na subida da API) |
| POST | `/admin/legacy/simulate/...` | **só em Development:** SQL direto na tabela, como um processo legado |

Exemplo de entrada do histórico:

```json
{
  "version": 3,
  "changeType": "Amended",
  "source": "api",
  "occurredAt": "2026-12-04T18:59:06.655+00:00",
  "performedBy": "joao",
  "reason": "Data errada",
  "changes": [
    { "field": "paymentDate", "from": "2026-11-05", "to": "2026-11-07" },
    { "field": "method", "from": "Pix", "to": "BankTransfer" }
  ]
}
```

## Decisões de design

- **Diff calculado na leitura, não gravado no evento.** O evento guarda o fato (os novos valores).
  O diff vem da reprodução do stream (`Payment.ReplayVersions`) mais o `PaymentComparer`.
  Isso permite comparar quaisquer duas versões, e não só versões vizinhas.
- **Evento e tabela na mesma transação.** O event store está no mesmo MySQL da tabela `payments`, em tabelas novas.
  Ou grava os dois, ou nenhum: o histórico nunca diverge da tabela por causa da API. A estrutura de `payments` não muda.
- **Concorrência otimista sem coluna de versão em `payments`.** A versão fica em `payment_streams`
  (`UPDATE ... WHERE version = esperada`) e o índice único `(stream_id, version)` é a segunda barreira.
  O `expectedVersion`, quando enviado, evita sobrescrever sem perceber a alteração de outra pessoa (409).
- **A API nunca sobrescreve o legado sem registrar.** Antes de cada comando, a linha real é comparada com a
  impressão digital (`row_hash`); se o legado mudou, a mudança é registrada primeiro e quem estava na versão antiga recebe 409.
- **Captura do legado plugável** (`ILegacyChangeCapture`). Hoje: reconciliação periódica, sem trigger e sem permissão
  especial. Em produção no Cloud SQL: pode ser trocada por Google Datastream → Pub/Sub sem mudar os eventos.
- **Eventos antigos nunca são revalidados.** `PaymentDetails.FromHistory` não aplica regras atuais,
  então mudar uma validação não impede carregar o histórico.
- **Nomes de evento estáveis** (`payment-amended`) no banco, mapeados em `EventTypeRegistry`.
  Assim, renomear uma classe C# não quebra a leitura de eventos já gravados.
- **Alteração sem mudança real é rejeitada (422)**, para não poluir o histórico.
- **Erros** seguem ProblemDetails: 422 para regra de negócio, 404 para não encontrado, 409 para conflito.

## Próximos passos para produção

- **Captura do legado em produção:** avaliar Google Datastream → Cloud Storage → Pub/Sub (ver a seção 9 da documentação), mantendo a reconciliação como rede de segurança.
- **Permissões:** o usuário da aplicação com só `INSERT`/`SELECT` em `payment_events` (append-only também no banco).
- **Projeção de auditoria** se um cliente tiver muitos milhares de eventos (hoje a auditoria lê todos os eventos do cliente).
- **Outbox / RabbitMQ** para avisar outros sistemas sobre alterações (fora do escopo desta etapa).
- **Autenticação**: tirar `performedBy` do token, e não de um header.
- **Upcasting/versionamento** de eventos quando o schema evoluir (`schema_version` já existe na tabela).
- **LGPD**: crypto-shredding para dados pessoais nos eventos, se houver.

## Licença

[MIT](LICENSE)
