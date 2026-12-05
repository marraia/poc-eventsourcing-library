# Contexto de build: raiz do repositório (para acessar a pasta certs/).

FROM node:22-alpine AS build
WORKDIR /app

# Certificados extras para redes com inspeção de HTTPS (veja certs/README.md).
COPY certs/ /tmp/certs/
COPY src/Payments.Web/package.json src/Payments.Web/package-lock.json ./
RUN if ls /tmp/certs/*.crt >/dev/null 2>&1; then \
      cat /tmp/certs/*.crt > /tmp/extra-ca.pem && export NODE_EXTRA_CA_CERTS=/tmp/extra-ca.pem; \
    fi; \
    npm ci

COPY src/Payments.Web/ ./
RUN npm run build

# nginx serve o build estático e repassa /api/* para o container da API (mesmo papel do proxy do Vite).
FROM nginx:1.27-alpine AS runtime
# Template: a imagem do nginx troca ${API_UPSTREAM} pelo valor do ambiente ao subir (só variáveis definidas).
ENV API_UPSTREAM=http://api:8080
COPY src/Payments.Web/nginx.conf /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
