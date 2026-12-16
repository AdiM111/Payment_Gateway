# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY src/PaymentGateway.Domain/PaymentGateway.Domain.csproj src/PaymentGateway.Domain/
COPY src/PaymentGateway.Application/PaymentGateway.Application.csproj src/PaymentGateway.Application/
COPY src/PaymentGateway.Infrastructure/PaymentGateway.Infrastructure.csproj src/PaymentGateway.Infrastructure/
COPY src/PaymentGateway.API/PaymentGateway.API.csproj src/PaymentGateway.API/

RUN dotnet restore src/PaymentGateway.API/PaymentGateway.API.csproj

FROM restore AS build
COPY src/PaymentGateway.Domain/ src/PaymentGateway.Domain/
COPY src/PaymentGateway.Application/ src/PaymentGateway.Application/
COPY src/PaymentGateway.Infrastructure/ src/PaymentGateway.Infrastructure/
COPY src/PaymentGateway.API/ src/PaymentGateway.API/

RUN dotnet build src/PaymentGateway.API/PaymentGateway.API.csproj \
    -c Release \
    --no-restore

FROM build AS publish
RUN dotnet publish src/PaymentGateway.API/PaymentGateway.API.csproj \
    -c Release \
    -o /app/publish \
    --no-build \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && chown -R $APP_UID:$APP_UID /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_RUNNING_IN_CONTAINER=true

COPY --from=publish --chown=$APP_UID:$APP_UID /app/publish ./

USER $APP_UID
EXPOSE 8080
STOPSIGNAL SIGTERM

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["curl", "-fsS", "http://127.0.0.1:8080/health/live"]

ENTRYPOINT ["dotnet", "PaymentGateway.API.dll"]
