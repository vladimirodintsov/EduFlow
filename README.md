# EduFlow

[Университетский MVP и сценарий демонстрации](docs/UNIVERSITY_MVP.md) · [Roadmap SaaS v1.2](docs/ROADMAP.md)

[Сборка и проверки в GitHub Actions](docs/development/CI.md) · [Окружение Codex Cloud](docs/development/CODEX_ENVIRONMENT.md)

Стек: Vue 3 (frontend) · C# / ASP.NET Core (backend) · PostgreSQL · Telegram-бот на Python (aiogram), общается с бэком по HTTPS.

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
dotnet dev-certs https
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=https://localhost:5001 \
  Accounts__PublicOrigin=https://localhost:5001 dotnet run --no-launch-profile --project backend/src/EduFlow.Api
```

Первые две команды выполняются один раз. [Работа с миграциями](docs/DATABASE.md#миграции-ef-core-в-a2).
Используйте только синтетические данные. Для полного прогона с тестовым аккаунтом выполните `bash scripts/codex/check.sh`. Cookie-сессия и выбор пространства описаны в [API A6](docs/ARCHITECTURE.md#api-рабочих-пространств-a6).

Vue использует cookie-сессию и API A4–A6. Подробности запуска за общим HTTPS origin и браузерных проверок описаны в [TESTING](docs/TESTING.md#a7--браузер-и-сессия). [Запуск Telegram-бота MVP](telegram-bot/README.md) требует отдельного ключа и HTTPS. Для демо используйте локальный запуск API выше.

## Через Docker Compose

```bash
docker compose up --build api
```

PostgreSQL использует отдельный том eduflow_a2_pgdata и БД eduflow_a2.
Старый том eduflow_pgdata оставьте отключённым. Не выполняйте down -v.
После готовности PostgreSQL запускается migrator. API стартует после его успешного выхода.
Порт контейнера API опубликован на 5000 для прокси. Для запросов Accounts используйте HTTPS-стенд или локальный HTTPS-запуск выше. Для тома A5 сначала подготовьте [роли A6](docs/DATABASE.md#миграция-tenantisolation-a6).

### A8 · Эксплуатация

Перед обновлением с T0 выполните раздел A8 из `scripts/db/bootstrap.sql`. [CLI, мониторинг, отзыв доступа, восстановление и чек-лист закрытой беты](docs/OPERATIONS.md). Допуск реальных данных и Telegram-доставки закрыт.
