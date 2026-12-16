# BLE-Loc server image. Build from the repository root:
#   docker build -f server/Dockerfile -t bleloc-server .
# Multi-arch: docker buildx build --platform linux/amd64,linux/arm64 -f server/Dockerfile .

# Tailwind CSS and TypeScript bundles (architecture independent).
FROM --platform=$BUILDPLATFORM mirror.gcr.io/library/node:22-bookworm-slim AS client
WORKDIR /src/server/src/BleLoc.Server/ClientApp
COPY server/src/BleLoc.Server/ClientApp/package.json server/src/BleLoc.Server/ClientApp/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY server/src/BleLoc.Server/ClientApp/ ./
# Tailwind scans the Razor views for class names.
COPY server/src/BleLoc.Server/Views/ ../Views/
COPY server/src/BleLoc.Server/wwwroot/ ../wwwroot/
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY proto/ proto/
COPY server/Directory.Build.props server/BleLoc.sln server/
COPY server/src/BleLoc.Protocol/BleLoc.Protocol.csproj server/src/BleLoc.Protocol/
COPY server/src/BleLoc.Simulation/BleLoc.Simulation.csproj server/src/BleLoc.Simulation/
COPY server/src/BleLoc.Server/BleLoc.Server.csproj server/src/BleLoc.Server/
RUN dotnet restore server/src/BleLoc.Server/BleLoc.Server.csproj -a $TARGETARCH
COPY server/src/ server/src/
COPY --from=client /src/server/src/BleLoc.Server/wwwroot/ server/src/BleLoc.Server/wwwroot/
RUN dotnet publish server/src/BleLoc.Server/BleLoc.Server.csproj -c Release -a $TARGETARCH --no-restore \
    -p:SkipClientBuild=true -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
LABEL org.opencontainers.image.title="BLE-Loc server" \
      org.opencontainers.image.description="BLE room and position tracking with ESP32 nodes" \
      org.opencontainers.image.licenses="Apache-2.0"
WORKDIR /app
COPY --from=build /app ./
COPY server/scenarios/demo-house.json /app/scenarios/demo-house.json
# Node firmware per board for OTA updates; CI fills the folder (firmware/tools/bundle.py).
COPY server/firmware-bundle/ /app/firmware/
ENV ASPNETCORE_ENVIRONMENT=Production \
    BleLoc__DataDir=/data \
    BleLoc__HttpPort=8080 \
    BleLoc__UdpPort=47900 \
    DOTNET_gcServer=0 \
    ASPNETCORE_HTTP_PORTS=
RUN mkdir -p /data && chown -R $APP_UID /data
VOLUME /data
EXPOSE 8080/tcp 47900/udp
USER $APP_UID
ENTRYPOINT ["dotnet", "BleLoc.Server.dll"]
