FROM node:24-alpine AS build
WORKDIR /src
ARG VITE_COTAFLOW_LOGIN_MODE
ARG VITE_COTAFLOW_OIDC_AUTHORITY
ARG VITE_COTAFLOW_OIDC_CLIENT_ID
ARG VITE_COTAFLOW_OIDC_SCOPE
ARG VITE_COTAFLOW_API_ORIGIN
COPY package.json package-lock.json ./
RUN npm ci
COPY index.html tsconfig.json vite.config.ts playwright.config.ts ./
COPY src/ ./src/
COPY tests/ ./tests/
COPY e2e/ ./e2e/
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.28-alpine
ENV NGINX_ENVSUBST_FILTER="^COTAFLOW_WEB_(OIDC|API)_ORIGIN$" \
    COTAFLOW_WEB_OIDC_ORIGIN="" \
    COTAFLOW_WEB_API_ORIGIN=""
COPY nginx.conf /etc/nginx/templates/default.conf.template
COPY --from=build /src/dist/ /usr/share/nginx/html/
