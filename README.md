# EduFlow

[Сборка и проверки в GitHub Actions](docs/development/CI.md) · [Окружение Codex Cloud](docs/development/CODEX_ENVIRONMENT.md)

Стек: Vue 3 (frontend) · C# / ASP.NET Core (backend) · PostgreSQL · Telegram-бот на Python (aiogram), общается с бэком по HTTP.

## Структура репозитория

```
EduFlow/
├── backend/                        # .NET solution (Clean Architecture)
│   ├── EduFlow.sln
│   ├── src/
│   │   ├── EduFlow.Api/            # ASP.NET Core Web API (контроллеры, DI, Program.cs)
│   │   ├── EduFlow.Application/    # интерфейсы, DTO, бизнес-логика
│   │   ├── EduFlow.Domain/         # сущности, enum'ы, без зависимостей
│   │   └── EduFlow.Infrastructure/ # EF Core, Npgsql, репозитории, миграции
│   └── tests/
│       └── EduFlow.UnitTests/
├── telegram-bot/                   # отдельный сервис, Python (aiogram)
│   ├── main.py
│   ├── app/
│   │   ├── config.py                # BOT_TOKEN, API_BASE_URL
│   │   ├── api_client.py             # httpx-клиент к EduFlow.Api
│   │   ├── dispatcher.py
│   │   └── handlers/
│   └── requirements.txt
├── frontend/                       # Vue 3 + Vite
│   ├── src/
│   │   ├── api/                    # axios-клиент
│   │   ├── components/
│   │   ├── router/
│   │   ├── stores/                 # pinia
│   │   └── views/
│   └── public/
├── .github/workflows/ci.yml        # build+test на пуш/PR
├── docker-compose.yml               # postgres + api + telegram-bot + frontend
├── .env.example
└── docs/
```

## Как сервисы связаны

```
Vue frontend  →  EduFlow.Api (C#)  →  PostgreSQL
                       ↑
              telegram-bot (Python)
```

Бот не трогает базу и не содержит бизнес-логики — только вызывает REST-эндпоинты `EduFlow.Api` через `httpx`. Внутри бэка: `Domain` ничего не знает про остальных, `Application` знает только про `Domain`, `Infrastructure` и `Api` знают про `Application`.

## Быстрый старт (локально, без Docker)

**Backend**

Нужны .NET SDK 10 и отдельный чистый локальный кластер PostgreSQL 16.
Выполните из корня с настроенным административным доступом для createdb и psql.
Пароли из local-passwords.sql предназначены только для локальной разработки.

```bash
createdb eduflow_a2
psql -X -v ON_ERROR_STOP=1 -d eduflow_a2 -f scripts/db/bootstrap.sql -f scripts/db/local-passwords.sql
dotnet tool restore
ConnectionStrings__Migrator='Host=localhost;Database=eduflow_a2;Username=eduflow_migrator;Password=local-migrator' \
  dotnet run --project backend/src/EduFlow.Migrator
export App__SyntheticTutorId="$(uuidgen)"
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --project backend/src/EduFlow.Api
```

Первые две команды выполняются один раз. [Работа с миграциями](docs/DATABASE.md#миграции-ef-core-в-a2).
Для повторных запусков сохраните тот же App__SyntheticTutorId. Новый UUID создаёт отдельный синтетический профиль в Development. До A6 используйте только тестовые данные.

**Telegram-бот (Python)**
```bash
cd telegram-bot
python -m venv .venv && source .venv/bin/activate
pip install -r requirements.txt
cp .env.example .env      # вписать BOT_TOKEN, при необходимости API_BASE_URL
python main.py
```

**Frontend**
```bash
cd frontend
npm install
npm run dev
```

## Через Docker Compose

```bash
# Задайте TELEGRAM_BOT_TOKEN в .env для запуска бота
docker compose up --build
```

PostgreSQL использует отдельный том eduflow_a2_pgdata и БД eduflow_a2.
Старый том eduflow_pgdata оставьте отключённым. Не выполняйте down -v.
После готовности PostgreSQL запускается migrator. API стартует после его успешного выхода.
Локальные адреса API и frontend — http://localhost:5000 и http://localhost:5173.
