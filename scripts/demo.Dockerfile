FROM node:24-bookworm-slim AS web
WORKDIR /web
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_ROOT=/usr/share/dotnet
WORKDIR /demo
COPY backend/ backend/
RUN dotnet build backend/tests/EduFlow.DatabaseChecks/EduFlow.DatabaseChecks.csproj \
 && dotnet build backend/src/EduFlow.Migrator/EduFlow.Migrator.csproj
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
    postgresql-16 python3-venv curl openssl \
 && rm -rf /var/lib/apt/lists/*
COPY telegram-bot/requirements.txt /tmp/requirements.txt
RUN python3 -m venv /opt/bot && /opt/bot/bin/python -m pip install --no-cache-dir -r /tmp/requirements.txt \
 && /opt/bot/bin/python -m pip check
COPY --from=web /usr/local/bin/node /usr/local/bin/node
COPY --from=web /web/ frontend/
COPY telegram-bot/ telegram-bot/
COPY scripts/ scripts/
ENV PATH="/usr/lib/postgresql/16/bin:${PATH}" EDUFLOW_DEMO_IMAGE=1 HOME=/home/app
USER app
ENTRYPOINT ["bash", "scripts/demo.sh"]
