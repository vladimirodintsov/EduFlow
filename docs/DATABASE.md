# PostgreSQL • v1.2

## Переход от fa3336a

|Текущая сущность|Целевая модель и преобразование|
|---|---|
|Tutor|Tenant и TenantMember с ролью Owner после проверки владельца. Имя и порог отмены сохранить. BotApiToken не копировать. TelegramChatId требует новой привязки|
|Student|Student в пространстве исходного TutorId. LessonPrice переводить в копейки только без потери точности. IsActive=false → архив. TelegramChatId не доказывает личность|
|InviteLink|Invitation. Старые коды не активировать, хранить факт использования в защищённом архиве|
|ScheduleTemplate|Availability с локальным днём, временем и признаком блокировки. Для каждой даты создавать Slot|
|Lesson|Pending → BookingRequest с проверкой срока, Confirmed/Completed/Cancelled → Lesson, Scheduled разобрать вручную. Weekly без надёжного ключа серии оставить отдельными уроками до сверки. Флаги напоминаний учесть при переносе будущих событий|
|Отсутствуют|Аккаунты, права, сессии, журнал операций и инфраструктура доставки создаются отдельно. Цена прошлых уроков неизвестна, автоматических начислений за импорт нет|

## Основные связи

```mermaid
erDiagram
    User ||--o{ TelegramLogin : authenticates
    User ||--o{ Session : opens
    User ||--o{ AccountChallenge : verifies
    User o|--o{ CredentialChallenge : verifies
    Tenant ||--o{ TenantMember : includes
    User ||--o{ TenantMember : joins
    TenantMember o|--o{ Session : selects
    Tenant ||--o{ WebNotice : scopes
    TenantMember ||--o{ WebNotice : receives
    Lesson o|--o{ BookingRequest : moveSource
    TenantMember ||--o{ LedgerEntry : accountOwner
    Tenant ||--o{ Student : owns
    Student ||--o{ Invitation : invites
    Student ||--o{ StudentAccess : grants
    User ||--o{ StudentAccess : uses
    TenantMember ||--o{ Availability : offers
    Availability o|--o{ Slot : generates
    TenantMember ||--o{ Slot : schedules
    Slot ||--o{ BookingRequest : receives
    Student ||--o{ BookingRequest : submits
    BookingRequest o|--o| Lesson : creates
    Slot ||--o| Occupancy : reserves
    BookingRequest o|--o| Occupancy : holds
    Lesson o|--o| Occupancy : takes
    TenantMember ||--o{ Series : teaches
    Student ||--o{ Series : attends
    Series o|--o{ Lesson : groups
    Student ||--o{ Lesson : attends
    Slot ||--o{ Lesson : hosts
    Lesson ||--o{ LessonEvent : records
    Student ||--o{ LedgerEntry : accounts
    Lesson o|--o{ LedgerEntry : charges
    LedgerEntry o|--o| LedgerEntry : reverses
    LedgerEntry o|--o| LedgerEntry : replacesReversal
    User ||--o{ BotAction : selects
    Tenant ||--o{ BotAction : scopes
    Tenant ||--o{ Command : deduplicates
    Tenant o|--o{ Audit : traces
    Tenant o|--o{ Outbox : queues
    Inbox o|--o{ Outbox : replies
```

## Словарь и общие ограничения

Логические имена. Каждая строка имеет PK Id UUID, CreatedAt timestamptz. G — глобальная, T — обязательный TenantId FK Tenant, M — TenantId FK допускает NULL только для системного события без пространства. T имеет UNIQUE (TenantId,Id). Все ссылки внутри пространства составные по TenantId и Id, включая необязательные при наличии значения. Ссылка на G по Id. В таблицах ниже → означает FK, U уникальный индекс, I индекс. У T все индексы начинаются с TenantId, кроме явно глобальных ключей поиска. Индексировать также все FK. Изменяемые записи имеют Version bigint для optimistic concurrency. Обязательные поля NOT NULL кроме отмеченных ? или условных связей. FK ON DELETE RESTRICT, каскадов нет. Сроки очистки утвердить по [SECURITY](SECURITY.md).

|Сущность|Область и данные|Индексы и инварианты|Жизненный цикл|
|---|---|---|---|
|User|G, учётная запись Identity, NormalizedEmail?, EmailConfirmed, PasswordHash?, SecurityStamp, State, lockout|U непустой NormalizedEmail, активному нужен подтверждённый способ|Блокировать, обезличивать после проверки оснований|
|TelegramLogin|G, веб-вход UserId→User, Issuer, Subject|U Issuer+Subject, U UserId. Subject — непрозрачная строка OIDC с точным сравнением|Удалить запись после повторной проверки. Её ID связывает доказательство восстановления с конкретной привязкой|
|Session|G, UserId→User, TokenHash, ActiveTenantId? и MemberId?→TenantMember, LastSeen, Expires, RevokedAt?|U TokenHash, I UserId+Expires, выбранное членство того же User через тройной FK, оба поля вместе|Отзыв, очистка истёкших|
|AccountChallenge|G, UserId→User, Purpose, TokenHash, BrowserHash, ExpiresAt, UsedAt?|U TokenHash, I ExpiresAt. Подтверждение Email при регистрации и сброс пароля A4|Атомарно погасить, очистить после TTL|
|CredentialChallenge|G, UserId?→User, SessionId?→AccountSession, Purpose, TokenHash, BrowserHash, IssuedAt, ExpiresAt, UsedAt?, Target?, LoginId?, ProtectedVerifier?, NonceHash?|U TokenHash, I ExpiresAt. Для привязки нужны User и сессия. Для Telegram recovery проверяется сохранённый LoginId|Условное погашение. Verifier защищён Data Protection и вместе с хешем nonce стирается при погашении state. Истёкшие записи очищает AccountCleanup|
|Tenant|G, корень пространства, Name, CurrencyCode, Zone, CutoffHours, LateFeeMode, NoShowPct, RequestTTL, State|I State, зона IANA, порог ≥0 (по умолчанию 24 ч), TTL >0 (2 ч по умолчанию)|Закрыть с отзывом прав, сохранить историю|
|TenantMember|T, UserId→User, Role, State|Глобальный I UserId, U UserId, U Id+UserId, частичный U TenantId для активного Owner, в MVP также для любого активного участника|Отзывать без удаления, активировать Tenant только с владельцем|
|Student|T, карточка, Name, Contact?, LegalStatus, BasisVersion?, EvidenceRef?, CheckedAt?, Price, CutoffOverride?, FeeOverride?, ArchivedAt?|I ArchivedAt+Name, Price ≥0, порог ≥0|Архив после разрешения будущих записей, сохранить расчёты|
|StudentAccess|T, StudentId→Student, UserId→User, Kind, VerifiedAt, RevokedAt?|Глобальный I UserId для выбора пространства, U активная пара StudentId+UserId, частичные U StudentId и U UserId для активного Self|Отзыв связи без удаления карточки. Guardian зарезервирован и запрещён в MVP|
|Invitation|T, StudentId→Student, IssuerId→TenantMember, Hash, Expires, UsedBy?→User, UsedAt?, RevokedAt?|Глобальный U Hash, I StudentId+Expires, одно погашение|Аннулировать при перевыпуске, очистить секрет по сроку|

Identity использует адаптированный User, роли пространства хранятся в TenantMember. Стандартные дополнительные таблицы Identity при выборе стандартного store проверить отдельно в snapshot. Пароли никогда не хранятся открыто.

|Сущность|Область и данные|Индексы и инварианты|Жизненный цикл|
|---|---|---|---|
|Availability|T, MemberId→TenantMember, Weekday, LocalTime, Zone, Minutes, From, Until?, Blocked|I MemberId+Weekday+From, день 1..7, Minutes >0, Until ≥ From|Закрывать интервал действия|
|Slot|T, MemberId→TenantMember, AvailabilityId?→Availability, Start, End, State|U MemberId+Start+End, I State+Start, End > Start, диапазон [Start,End)|Закрывать, сохранять при ссылках|
|BookingRequest|T, MemberId→TenantMember, SlotId→Slot, StudentId→Student, Status, Expires, DecidedBy?→TenantMember, DecidedAt?, Note?, Price, Cutoff, FeeMode, NoShowPct, Kind, SourceLessonId?→Lesson, SourceVersion?|I Status+Expires, U SlotId при Pending, Expires > CreatedAt, Price ≥0|Хранить терминальные решения|
|Occupancy|T, SlotId→Slot, MemberId→TenantMember, Span tstzrange, Kind, RequestId?→BookingRequest, LessonId?→Lesson|U SlotId, U RequestId, U LessonId, исключение пересечений ниже. Hold только с заявкой, Lesson только с уроком, Block без обоих, MoveUnion с обеими ссылками|Операционная запись, удалять при освобождении в транзакции|
|Series|T, MemberId→TenantMember, StudentId→Student, Weekday, LocalTime, Zone, Minutes, From, Until?, State|I MemberId+From, положительная длительность, Until отсутствует либо ≥ From|Закрывать. При разделении сохранять обе части|
|Lesson|T, MemberId→TenantMember, SlotId→Slot, StudentId→Student, SeriesId?→Series, OriginalDate?, Exception, RequestId?→BookingRequest, Status, Price?, Cutoff, FeeMode, NoShowPct, Zone, Imported|U RequestId, U SeriesId+OriginalDate для серии, I StudentId+Status, цена ≥0 и обязательна кроме исторического импорта|Терминальные экземпляры сохранять|
|LessonEvent|T, LessonId→Lesson, ActorId?→User, Type, Before, After, Reason?, At|U LessonId+Version урока, I At, снимки времени, статуса, политики и цены|Только добавление, архив вместе с уроком|
|LedgerEntry|T, StudentId→Student, LessonId?→Lesson, AuthorId→TenantMember, TeacherId→TenantMember, CurrencyCode, Kind, Delta bigint, At, RecordedAt, ReversesId?→LedgerEntry, ReplacementForReversalId?→LedgerEntry, Reason?, OperationKey|U OperationKey, U ReversesId, U ReplacementForReversalId, частичный U LessonId для Charge/LateFee/NoShowFee без ссылок на сторно или замену, I TeacherId+StudentId+At и I At+Kind, валюта RUB, Delta ≠0|UPDATE/DELETE запрещены роли приложения. Сторно новой строкой|

Для Occupancy требуется btree_gist и EXCLUDE USING gist (TenantId WITH =, MemberId WITH =, Span WITH &&). Span конечный непустой [). Обычно он точно повторяет Slot. Отложенный constraint trigger при изменении любой связанной таблицы проверяет взаимную однозначность Block↔Blocked, Lesson↔Confirmed и Hold↔Pending с совпадением слотов. Единственное исключение — MoveUnion одновременно покрывает Confirmed и Pending Move. SlotId указывает цель, исходный слот доступен через LessonId. Требуются пересечение, разные интервалы, точное объединение и совпадение SourceLessonId. Для раздельных интервалов остаются две записи. При замене сначала удалить прежнюю занятость под блокировкой, затем вставить новую в той же транзакции. GiST проверяется сразу. Время исторических слотов неизменно.

В дополнение к TenantId включить MemberId в FK Slot→Availability, Lesson/BookingRequest/Occupancy→Slot и Occupancy→заявка/урок. В FK Lesson→Series, Lesson→исходную New и Move→Lesson включить MemberId и StudentId. При создании сверять слот New с уроком, после переноса сохранять RequestId. Для каждого целевого набора колонок нужен соответствующий безусловный UNIQUE. Активность преподавателя проверять при записи, исторические ссылки сохранять. Активная StudentAccess требует VerifiedAt и отсутствия RevokedAt.

|Сущность|Область и данные|Индексы и инварианты|Жизненный цикл|
|---|---|---|---|
|WebNotice|T, MemberId→TenantMember, EventKey, Kind, ResourceRef, ReadAt?|U MemberId+EventKey, I MemberId+ReadAt+CreatedAt, права проверять при открытии|Очистка по сроку без удаления решения|
|Command|T, ActorId→User, Operation, Key, PayloadHash, ResultRef|U ActorId+Operation+Key, результат — непривилегированная ссылка, I CreatedAt|Хранить весь период повтора, финансовые ключи постоянно в журнале|
|BotAction|T, UserId→User, AccessId?→StudentAccess либо MemberId?→TenantMember, Hash, Action, ResourceRef, ExpectedVersion, Expires, UsedAt?|Глобальный U Hash, I Expires, строго одна связь с этим User|Одноразовая, очистить по TTL|
|Inbox|G, BotId, KeyType, ExternalKey, Expires?, State, Ack, ReceivedAt|U BotId+KeyType+ExternalKey, I ReceivedAt, тип Update хранит update_id строкой, тип Nonce — nonce подписи до конца окна, без полного сообщения|Оставить компактные ключи дедупликации|
|Outbox|M, InboxId?→Inbox, RecipientId→User, Channel, EventKey, SubjectRef?, DueAt, Status, LeaseHash?, LeaseUntil?, Attempts, ErrorCode?|Глобальный U EventKey с областью, адресатом, типом и версией, глобальные I Status+DueAt и LeaseUntil для очереди, Attempts ≥0|После доставки очистить payload, сохранить ключ. Dead до разбора|
|Audit|M, ActorId?→User, Action, ResourceRef?, Outcome, TraceId, At|I At, I ActorId+At, I TraceId, для системы фиксировать источник|Только добавление, защищённый архив, удаление по политике|

Поля Ref — тип и ID для трассировки или повторной загрузки, не дают прав и не заменяют доменные FK. Для почты подтверждения Outbox ссылается на ожидающего пользователя, одноразовый материал хранить зашифрованным до отправки. Для глобального поиска ключа и выбора очереди — ограниченные функции из SECURITY.

## Переход к EF Core Migrations

A2 создаёт начальную миграцию и snapshot на пустой отдельной БД, A3 и следующие задачи добавляют последовательные изменения модели. Единственный migrator с DDL, runtime без DDL и EnsureCreated. Проверить установку с нуля, повтор без изменений, версию схемы и синтетические fixtures. Не применять Initial поверх EnsureCreated. Старую тестовую БД оставить без изменений и без подключения к SaaS. Импорт, ручное заполнение истории миграций и удаление не входят в план. Таблица соответствия выше справочная. При отдельном решении о переносе сначала проверить восстановление копии и согласовать карту данных. Любое удаление требует отдельного разрешения.

## Ограничения v1.2

- LateFeeMode, FeeMode и заданный FeeOverride допускают только 0 или 100. NoShowPct от 0 до 100 включительно, целое значение с шагом 1. Снимки BookingRequest и Lesson обязательны для новых записей. LedgerEntry.TeacherId обозначает преподавателя счёта независимо от автора. Сверять с преподавателем урока, все агрегаты и корректировки ограничивать тем же счётом.
- Kind=New исключает SourceLessonId и SourceVersion. Только New создаёт Lesson по RequestId. Move требует оба поля и совпадение ученика и преподавателя с оригиналом. Частичный U SourceLessonId при Pending и Kind=Move. После Approved проверять перемещение по LessonEvent с идентификатором заявки. Исторические ссылки на исходную заявку сохранять. NoShow терминален.
- Invitation хранит только хеш токена. Использование и отзыв взаимоисключающие, UsedBy и UsedAt заполняются вместе. Частичный U StudentId для непогашенной и неотозванной ссылки, при перевыпуске закрывать также просроченные. Активная StudentAccess создаётся сразу.

### Валюта и журнал

Tenant.CurrencyCode обязателен, фиксируется при создании, в бете CHECK на RUB. LedgerEntry(TenantId, CurrencyCode) ссылается на UNIQUE Tenant(Id, CurrencyCode). Цены и операции хранятся целыми минимальными единицами валюты пространства, в бете копейками. Для будущих пространств возможно расширить список ISO 4217 и масштаб единицы. Смена валюты, конвертация и смешанные расчёты исключены.

LedgerEntry(TenantId, LessonId, TeacherId, StudentId) → UNIQUE Lesson(TenantId, Id, MemberId, StudentId). Payment положителен без урока, исходное списание отрицательно и требует урока соответствующего терминального статуса. При commit проверять сумму по снимку и ровно одно исходное списание при ненулевой плате, ноль строк при бесплатном исходе. Уникальность по LessonId общая для трёх типов списания. Ссылки сторно и замены взаимоисключающие, включают TenantId, TeacherId и StudentId с соответствующим UNIQUE цели. Под блокировкой оригинала проверять тот же урок (включая NULL), класс, точное отрицание суммы для сторно и единственную замену по сторно. Запретить циклы и сторно сторно. Исправление неверного ученика создаёт независимый платёж после сторно.

## Миграции EF Core в A2

[Подготовка новой БД](../README.md#быстрый-старт-локально-без-docker) выполняется администратором.
scripts/db/bootstrap.sql создаёт независимые роли и схему ef. Для каждого окружения
нужны собственные пароли. В Compose используются только локальные тестовые значения.

После изменения модели выполните из корня с SDK 10, заменив AddExample именем изменения.

```bash
dotnet tool restore
dotnet ef migrations add AddExample --context AppDbContext -p backend/src/EduFlow.Infrastructure -o Persistence/Migrations
dotnet ef migrations has-pending-model-changes --context AppDbContext -p backend/src/EduFlow.Infrastructure
```

Фабрика DatabaseOptions использует те же настройки Npgsql и времени, что и API.
Проверьте Up, Down и snapshot в backend/src/EduFlow.Infrastructure/Persistence/Migrations.
Сохраните их в одном коммите. Не редактируйте применённые миграции.

Передайте только процессу migrator переменную ConnectionStrings__Migrator с ролью
eduflow_migrator и выполните `dotnet run --project backend/src/EduFlow.Migrator`.
Процесс берёт блокировку PostgreSQL, проверяет последовательность версий в
ef."__EFMigrationsHistory" и применяет недостающие миграции. При отказе на непустой
БД без истории проверьте адрес и выделите новую пустую БД. Не исправляйте историю вручную.

API получает отдельные подключения ConnectionStrings__Default и ConnectionStrings__Accounts.
API сверяет историю миграций и проверяет обе роли при старте.
Проверка версий не обнаруживает произвольные ручные изменения объектов PostgreSQL.

## A3 • временная модель

MultiTenantFoundation применяется после InitialCreate только к пустым бизнес-таблицам.
В A2 нет проверяемого соответствия Tutor и User. При наличии строк миграция останавливается
до изменения таблиц. Для разработки выделите новую БД и сохраните старую отдельно.
Down также требует пустых таблиц.

Users сохраняет UUID для расширения в A4. TenantMember связывает пользователя с пространством.
Tutor использует Id членства и хранит имя и тестовый chat id. Порог отмены хранится в Tenant.
Для активации создайте Draft, добавьте активного Owner, затем переведите Tenant в Active
в одной транзакции. Перед отзывом владельца выведите пространство из Active.
Два частичных индекса позволяют впоследствии снять ограничение MVP отдельно от уникальности Owner.

В A6 удалены публичные legacy-маршруты и настройка синтетического профиля.
DTO кабинета сохраняют цены в рублях, дни 0–6 и формат времени до замены модулей.

Runtime не имеет DELETE на таблицах A3. DELETE карточки и IsActive=false ставят ArchivedAt.
Триггер в той же транзакции отменяет Pending и будущие Scheduled/Confirmed по зоне Tenant,
сохраняя завершённые занятия, историю и ссылки. Архивный шаблон исключается из выбора.
DatabaseChecks в check.sh проверяет отдельные чистую, переходную и заполненную A2 базы.


### Миграция AccountsIdentity (A4)

Миграция следует за ArchiveGuards и сохраняет UUID и ссылки существующих Users. У строк A3 адрес, пароль и SecurityStamp пустые, состояние Pending. PostgreSQL разрешает несколько NULL в уникальном индексе NormalizedEmail. Identity работает через адаптер к Users. Роли Owner хранятся в TenantMembers.

AccountChallenges хранит хеш секрета, хеш браузера, цель, срок и время погашения. Условный UPDATE погашает доказательство в транзакции с подтверждением Email или сменой пароля. AccountSessions хранит хеш cookie, снимок SecurityStamp, User-Agent, время входа, последнего обращения, истечения и отзыва. AccountAudits фиксирует события с UUID аккаунта и без секретов. Просроченные Challenge, сессии и зависшие регистрации периодически удаляются. Существующие связи защищены FK RESTRICT.

Tenant.ProvisionedForUserId уникален для непустых значений и фиксирует результат первого выбора роли преподавателя. Транзакция блокирует User, записывает Tenant в Draft и активного Owner, переводит Tenant в Active и ротирует текущую сессию.

A5 добавляет миграцию `TelegramOidcCredentials` после `AccountsIdentity`. Записи User, Email и действующие сессии A4 сохраняются. Глобальные уникальные индексы защищают Telegram OIDC и нормализованный Email. Изменения способов и восстановление сериализуются блокировкой User. Успешное изменение, новый security stamp, отзыв сессий и аудит фиксируются одной транзакцией. Адреса для ожидающих уведомлений хранятся в `AccountAudits.PendingNoticeEmail` до отправки или истечения срока доставки.


## Миграция TenantIsolation (A6)

Миграция следует за `TelegramOidcCredentials`. Она сохраняет аккаунты, сессии и Tenant, дополняет отсутствующие профили Tutor активных владельцев. Существующие сессии начинают с пустым выбором и нулевой версией. Парность `ActiveTenantId` и `ActiveMemberId` проверяет CHECK. Составной FK `(ActiveTenantId, ActiveMemberId, UserId)` исключает сохранение чужого членства. Версия выбора отдельна от версии строк EF.

Для новой БД роли создаёт `scripts/db/bootstrap.sql`. Перед обновлением БД A5 выполните административным подключением в целевой БД следующий блок один раз и выдайте `eduflow_accounts` отдельные учётные данные. Остальные команды bootstrap уже выполнены для существующей БД.

```sql
CREATE ROLE eduflow_accounts LOGIN NOINHERIT;
GRANT USAGE ON SCHEMA public TO eduflow_accounts;
CREATE ROLE eduflow_workspace NOLOGIN NOINHERIT;
GRANT eduflow_workspace TO eduflow_migrator WITH INHERIT FALSE;
GRANT USAGE ON SCHEMA public TO eduflow_workspace;
```

|Подключение|Права после A6|
|---|---|
|ConnectionStrings__Default, `eduflow_runtime`|История EF на чтение, данные пространства под RLS. На Tenant доступна настройка порога отмены. Физический DELETE заблокирован на всех семи таблицах.|
|ConnectionStrings__Accounts, `eduflow_accounts`|Глобальные Users, AccountSessions, AccountChallenges, AccountAudits, CredentialChallenges, TelegramLogins. Обнаружение и создание пространства через узкие функции. Таблицы пространства недоступны.|
|ConnectionStrings__Migrator, `eduflow_migrator`|Владелец таблиц и схемы `ef`. В процессе API подключения с этой ролью нет.|
|`eduflow_workspace`|NOLOGIN. Владелец трёх функций `ef.list_workspaces`, `ef.lock_workspace` и `ef.provision_workspace`. Политики доступа только к метаданным Tenants, TenantMembers и Tutors. Функции закрыты для PUBLIC, имеют фиксированный search_path.|

RLS включён и принудителен для `Tenants` по `Id` и для `TenantMembers`, `Tutors`, `Students`, `ScheduleTemplates`, `Lessons`, `InviteLinks` по `TenantId`. Политики `USING` и `WITH CHECK` сопоставляют UUID с транзакционным `app.tenant_id`. Пустой контекст скрывает все строки и блокирует вставку. Составные FK и триггеры A3 продолжают проверять вложенные ссылки и сохранять историю. Обратная миграция снимает политики и удаляет сохранённый выбор пространства, сохраняя аккаунты и бизнес-строки.

## T0 · TelegramTransport

Для новой БД роли создаёт bootstrap.sql. На БД с BotAccess перед миграциями TelegramTransport и RestrictBotWriters администратор однократно выполняет раздел T0 из `scripts/db/bootstrap.sql`. Если TelegramTransport уже применена, добавьте только `CREATE ROLE eduflow_bot_job LOGIN NOINHERIT;`. Передайте API отдельные учётные данные `eduflow_bot` через `ConnectionStrings__Bot` и `eduflow_bot_job` через `ConnectionStrings__BotJob`. Python не нужны подключения к БД. Остановите старый polling перед обновлением. Откат требует согласованной резервной копии, чтобы не удалить необработанную очередь.

Один бот и один канал на БД. `ef.bot_inbox` сохраняет ключи MVP `u:<update_id>` и результат обработки. Для старых записей результат принятия — accepted. Ключи `n:<nonce>` удаляются при следующей аутентификации через три минуты. Смена сервисного ключа сохраняет дедупликацию. Замена самого Telegram-бота требует разделения ключей и очередей.

`ef.bot_outbox` содержит ответы и напоминания. Область и ключ update определяют ответ, для напоминания используются пространство, урок, версия, интервал и карточка. До T1 получатель определяется через проверенную связь MVP с карточкой. OIDC subject не используется. Для общего меню без TenantId повторно проверяются все включённые связи. Флаги напоминаний MVP означают постановку в очередь. Результат доставки хранится в Outbox.

Обе таблицы под FORCE RLS. Роль `eduflow_runtime` видит только метаданные очереди в области RLS. Она может менять `app.tenant_id`, поэтому запись защищена отдельно правами EXECUTE и проверкой `session_user`. Функции записи разрешены только `eduflow_bot` для глобальных операций и `eduflow_bot_job` для команд внутри TenantOperation. Вторая роль использует политики A6 и фиксирует привязку, бизнес-операцию, Inbox и Outbox в одной транзакции. У обеих ролей нет прямого доступа к таблицам транспорта. Функции очереди с фиксированным search_path принадлежат `eduflow_queue` (NOLOGIN). Запись Sent очищает payload. Dead хранит данные до разбора в A8, включая блокировку получателя при blocked.

## A8 · Operations

После RestrictBotWriters и до миграции Operations выполнить раздел A8 из scripts/db/bootstrap.sql один раз на кластер. Обе новые роли NOLOGIN. Индивидуальным временным логинам разрешается только eduflow_operator с EXECUTE ef.ops. Владелец функции eduflow_ops_owner получает отдельные политики RLS для очередей, блокировки Tenant и проверки Owner. Не выдавать членство в этой роли приложению и операторам. Права A6/T0 не расширяются. ef.worker хранит только последнее время опроса, доступ к записи через ef.heartbeat у eduflow_bot.

ef.audit — закрытый журнал с FORCE RLS. Триггеры семи таблиц A6 и Outbox добавляют UUID, источник и операцию внутри транзакции. principal берётся из session_user. actor и trace передаются TenantOperation локально в транзакции, не используются для авторизации и не доказывают личность при компрометации приложения. При отсутствии контекста используется номер транзакции. Accounts может обновлять в AccountAudits только поля доставки. В ef.audit изменения через CLI записывают requested и исход с одним trace, включая отказы по состоянию. Ошибки до commit требуют независимого журнала шлюза. Порядок доступа и восстановления описан в [инструкции A8](OPERATIONS.md).
