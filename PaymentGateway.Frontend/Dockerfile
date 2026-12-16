# syntax=docker/dockerfile:1

FROM node:22-alpine AS build
WORKDIR /app

COPY PaymentGateway.Frontend/package.json PaymentGateway.Frontend/package-lock.json ./
RUN npm ci

COPY PaymentGateway.Frontend/ ./

ARG VITE_API_BASE_URL=
ARG VITE_APP_ENV=staging
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL \
    VITE_APP_ENV=$VITE_APP_ENV

RUN npm run typecheck && npm run build

FROM nginxinc/nginx-unprivileged:alpine AS final
COPY PaymentGateway.Frontend/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html

EXPOSE 8080
STOPSIGNAL SIGQUIT

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/nginx-health"]

CMD ["nginx", "-g", "daemon off;"]
