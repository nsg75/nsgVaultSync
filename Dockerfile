# nsgVaultSync – the release image: build with the .NET 10 SDK, run on the ASP.NET Core runtime as the user "app", with the official
# Bitwarden CLI (open-source build) at a fixed version whose SHA-256 is checked (the digest GitHub publishes for the release file).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_VERSION=0.0.0-local
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY Directory.Build.props ./
COPY src/NsgVaultSync.Web/NsgVaultSync.Web.csproj src/NsgVaultSync.Web/
RUN dotnet restore src/NsgVaultSync.Web/NsgVaultSync.Web.csproj
COPY src/ src/
RUN dotnet publish src/NsgVaultSync.Web/NsgVaultSync.Web.csproj --configuration Release --no-restore --output /app/publish \
        -p:UseAppHost=false -p:InformationalVersion="$APP_VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS cli
ARG BW_VERSION=2026.11.1
ARG BW_SHA256=242d77fa741230cbc2f4972eecfc709c73e431cb46adfbd6dade1f367e5a5262
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl unzip ca-certificates \
 && curl -fsSL -o /tmp/bw.zip "https://github.com/bitwarden/clients/releases/download/cli-v${BW_VERSION}/bw-oss-linux-${BW_VERSION}.zip" \
 && echo "${BW_SHA256}  /tmp/bw.zip" | sha256sum -c - \
 && unzip -q /tmp/bw.zip -d /tmp/bw \
 && install -m 0755 /tmp/bw/bw /usr/local/bin/bw

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG APP_VERSION=0.0.0-local
ARG VCS_REF=unknown
LABEL org.opencontainers.image.title="nsgVaultSync" \
      org.opencontainers.image.description="Hält eine Reserve des Bitwarden-Tresors in Vaultwarden aktuell" \
      org.opencontainers.image.version="$APP_VERSION" \
      org.opencontainers.image.revision="$VCS_REF"
ENV ASPNETCORE_URLS=http://+:8080 \
    HTTP_PORTS="" \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    NSGVAULTSYNC_DATA_DIR=/data \
    NSGVAULTSYNC_WORK_DIR=/dev/shm/nsgvaultsync \
    NSGVAULTSYNC_BW=/usr/local/bin/bw \
    TZ=Europe/Berlin
# curl for the health check, tzdata for the local time of the reminder, the CA certificates for the CLI.
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl tzdata ca-certificates \
 && rm -rf /var/lib/apt/lists/*
COPY --from=cli /usr/local/bin/bw /usr/local/bin/bw
WORKDIR /app
COPY --from=build /app/publish ./
RUN mkdir -p /data && chown -R app:app /data && chmod 0700 /data
USER app
EXPOSE 8080
VOLUME ["/data"]
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/api/health || exit 1
ENTRYPOINT ["dotnet", "NsgVaultSync.Web.dll"]
