# Stage 1: Build
# #509: tag + digest deixam o build reproduzivel; o Dependabot docker propoe o digest novo em PR.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src

COPY ["nuget.config", "."]
COPY ["Directory.Build.props", "."]
COPY ["Directory.Packages.props", "."]
COPY ["HemodinksAPI.Api/HemodinksAPI.Api.csproj", "HemodinksAPI.Api/"]
COPY ["HemodinksAPI.Application/HemodinksAPI.Application.csproj", "HemodinksAPI.Application/"]
COPY ["HemodinksAPI.Domain/HemodinksAPI.Domain.csproj", "HemodinksAPI.Domain/"]
COPY ["HemodinksAPI.Infrastructure/HemodinksAPI.Infrastructure.csproj", "HemodinksAPI.Infrastructure/"]
COPY ["Hemodinks.ServiceDefaults/Hemodinks.ServiceDefaults.csproj", "Hemodinks.ServiceDefaults/"]
RUN dotnet restore "HemodinksAPI.Api/HemodinksAPI.Api.csproj"

COPY . .
WORKDIR "/src/HemodinksAPI.Api"

# Stage 2: Publish
FROM build AS publish
ARG TARGETARCH
ARG PUBLISH_READY_TO_RUN=true
RUN case "${TARGETARCH:-amd64}" in amd64) RID=linux-x64 ;; arm64) RID=linux-arm64 ;; *) exit 1 ;; esac \
    && dotnet publish "HemodinksAPI.Api.csproj" -c Release -r "$RID" --self-contained false \
       -o /app/publish /p:UseAppHost=false /p:PublishReadyToRun=$PUBLISH_READY_TO_RUN

# Stage 3: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS final
WORKDIR /app
EXPOSE 8080

COPY --from=publish /app/publish .

# CVE-2026-136270 (glibc, HIGH): a base aspnet:10.0 de 08/12/2026 ainda traz libc6 2.39-0ubuntu8.12; a correcao
# (8.13) ja esta no noble-security. Atualiza so a glibc; remover quando a imagem base trouxer a versao corrigida.
RUN apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade libc6 libc-bin \
    && rm -rf /var/lib/apt/lists/*

# #371: roda sem root. O binario, o agente New Relic e a configuracao continuam de root (somente
# leitura para o processo); so os diretorios gravados em runtime pertencem ao usuario `app` da
# imagem base ($APP_UID): logs (Serilog, observacoes de seguranca, New Relic) e o storage local
# usado fora de producao sem Azure Storage.
RUN mkdir -p /app/logs /app/local-storage \
    && chown "$APP_UID" /app/logs /app/local-storage
USER $APP_UID

ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://+:8080
# Configuration files are immutable in the container. Avoid consuming an
# inotify instance only to watch appsettings files that cannot change at runtime.
ENV DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE=false
ENV CORECLR_PROFILER={36032161-FFC0-4B61-B559-F6C5D41BAE5A}
ENV CORECLR_NEWRELIC_HOME=/app/newrelic
ENV CORECLR_PROFILER_PATH=/app/newrelic/libNewRelicProfiler.so
ENV NEWRELIC_LOG_DIRECTORY=/app/logs

ENTRYPOINT ["dotnet", "HemodinksAPI.Api.dll"]
