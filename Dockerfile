# Source-built linux/amd64 image for this fork (including its slskd integration).
# .NET 6 is required by this checkout and is EOL; upgrade the application before
# treating this image as a long-term supported deployment.
FROM node:20-bookworm-slim AS frontend
WORKDIR /build
RUN npm install --global --force yarn@1.22.19
COPY package.json yarn.lock .yarnrc ./
RUN yarn install --frozen-lockfile --ignore-engines --network-timeout 120000
COPY frontend ./frontend
COPY tsconfig.json ./
RUN ./node_modules/.bin/webpack --config ./frontend/build/webpack.config.js --env production \
    && test -s /build/_output/UI/index.html

FROM mcr.microsoft.com/dotnet/sdk:6.0-jammy AS backend
WORKDIR /build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
COPY src ./src
COPY Logo ./Logo
# Debug avoids the repository's release-only Sentry symbol-upload target.
# Publish Mono separately: the POSIX assembly is dynamically loaded at runtime.
RUN dotnet publish src/NzbDrone.Console/Readarr.Console.csproj \
      -c Debug -f net6.0 -r linux-x64 --self-contained false \
      -p:RuntimeIdentifiers=linux-x64 -p:EnableAnalyzers=false \
      -p:TreatWarningsAsErrors=false -o /publish \
    && dotnet publish src/NzbDrone.Mono/Readarr.Mono.csproj \
      -c Debug -f net6.0 -r linux-x64 --self-contained false \
      -p:RuntimeIdentifiers=linux-x64 -p:EnableAnalyzers=false \
      -p:TreatWarningsAsErrors=false -o /publish \
    && test -s /publish/Readarr.dll \
    && test -s /publish/Readarr.Mono.dll \
    && test -s /publish/libMonoPosixHelper.so \
    && test -s /publish/System.Data.SQLite.dll

FROM mcr.microsoft.com/dotnet/aspnet:6.0-jammy AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl libmediainfo0v5 libsqlite3-0 \
    && rm -rf /var/lib/apt/lists/* \
    && groupadd --gid 1000 readarr \
    && useradd --uid 1000 --gid 1000 --home-dir /config --no-create-home --shell /usr/sbin/nologin readarr \
    && mkdir -p /app/readarr /config /books /downloads \
    && chown readarr:readarr /config /books /downloads
WORKDIR /app/readarr
COPY --from=backend /publish/ ./
COPY --from=frontend /build/_output/UI/ ./UI/
COPY LICENSE.md ./LICENSE.md
ENV HOME=/config \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    Readarr__Server__BindAddress=0.0.0.0 \
    Readarr__Server__Port=8787 \
    Readarr__Update__Automatically=false
# Authentication remains mandatory. Complete initial setup through the UI.
# Publish with -p 127.0.0.1:8787:8787 unless remote exposure is intentional.
# Bind mounts must be writable by UID:GID 1000:1000 (or an explicit --user).
USER 1000:1000
EXPOSE 8787
VOLUME ["/config", "/books", "/downloads"]
# /ping is unauthenticated, and does not require storing an API key in the image.
HEALTHCHECK --interval=30s --timeout=5s --start-period=90s --retries=3 \
    CMD curl --fail --silent http://127.0.0.1:8787/ping >/dev/null || exit 1
ENTRYPOINT ["dotnet", "/app/readarr/Readarr.dll", "/nobrowser", "/data=/config"]
