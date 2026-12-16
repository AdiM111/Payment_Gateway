# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY src/PaymentGateway.Domain/PaymentGateway.Domain.csproj src/PaymentGateway.Domain/
COPY src/PaymentGateway.Application/PaymentGateway.Application.csproj src/PaymentGateway.Application/
COPY src/PaymentGateway.Infrastructure/PaymentGateway.Infrastructure.csproj src/PaymentGateway.Infrastructure/
COPY src/PaymentGateway.Worker/PaymentGateway.Worker.csproj src/PaymentGateway.Worker/

RUN dotnet restore src/PaymentGateway.Worker/PaymentGateway.Worker.csproj

FROM restore AS build
COPY src/PaymentGateway.Domain/ src/PaymentGateway.Domain/
COPY src/PaymentGateway.Application/ src/PaymentGateway.Application/
COPY src/PaymentGateway.Infrastructure/ src/PaymentGateway.Infrastructure/
COPY src/PaymentGateway.Worker/ src/PaymentGateway.Worker/

RUN dotnet build src/PaymentGateway.Worker/PaymentGateway.Worker.csproj \
    -c Release \
    --no-restore

FROM build AS publish
RUN dotnet publish src/PaymentGateway.Worker/PaymentGateway.Worker.csproj \
    -c Release \
    -o /app/publish \
    --no-build \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app

RUN chown -R $APP_UID:$APP_UID /app

ENV DOTNET_EnableDiagnostics=0 \
    DOTNET_RUNNING_IN_CONTAINER=true

COPY --from=publish --chown=$APP_UID:$APP_UID /app/publish ./

USER $APP_UID
STOPSIGNAL SIGTERM

# Dependency-aware health check: requires Worker PID 1 AND recent (<2m) SQL Server-verified healthy probe
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD ["sh", "-c", "grep -qa PaymentGateway.Worker.dll /proc/1/cmdline && find /tmp/pg-worker-health.json -type f -mmin -2 | grep -q . && grep -q '\"healthy\":true' /tmp/pg-worker-health.json"]

ENTRYPOINT ["dotnet", "PaymentGateway.Worker.dll"]
