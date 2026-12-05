# Contexto de build: raiz do repositório (o docker-compose.yml já faz isso).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Certificados extras para redes com inspeção de HTTPS (veja certs/README.md). Sem arquivos .crt, não muda nada.
COPY certs/ /usr/local/share/ca-certificates/extra/
RUN update-ca-certificates

# A biblioteca Marraia.EventSourcing vem como código-fonte (submódulo git em lib/), até ser publicada no NuGet.
# Se a pasta estiver vazia, rode antes: git submodule update --init
COPY lib/marraia-eventsourcing/ lib/marraia-eventsourcing/
RUN test -f lib/marraia-eventsourcing/Marraia.EventSourcing.slnx ||     (echo "Biblioteca ausente em lib/marraia-eventsourcing. Rode: git submodule update --init"; exit 1)

# Restore em camada separada: só é refeito quando algum .csproj muda.
COPY nuget.config ./
COPY src/Payments.Domain/Payments.Domain.csproj src/Payments.Domain/
COPY src/Payments.Application/Payments.Application.csproj src/Payments.Application/
COPY src/Payments.Infrastructure/Payments.Infrastructure.csproj src/Payments.Infrastructure/
COPY src/Payments.Api/Payments.Api.csproj src/Payments.Api/

# --disable-parallel e novas tentativas: deixam o restore estável em redes lentas ou instáveis dentro do Docker.
RUN for attempt in 1 2 3; do \
      dotnet restore src/Payments.Api/Payments.Api.csproj --disable-parallel && exit 0; \
      echo "dotnet restore falhou (tentativa $attempt de 3). Tentando novamente..."; sleep 5; \
    done; \
    echo "Não foi possível baixar os pacotes do NuGet. Se o erro for UntrustedRoot, veja certs/README.md."; exit 1

COPY src/Payments.Domain/ src/Payments.Domain/
COPY src/Payments.Application/ src/Payments.Application/
COPY src/Payments.Infrastructure/ src/Payments.Infrastructure/
COPY src/Payments.Api/ src/Payments.Api/
RUN dotnet publish src/Payments.Api/Payments.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Payments.Api.dll"]
