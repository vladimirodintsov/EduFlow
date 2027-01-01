# EduFlow · бот ученика

Используйте выделенного тестового бота и синтетические карточки. Подходит Python 3.12. Выполните миграции по [инструкции API](../README.md) и перед запуском API задайте переменные в его терминале.

```bash
umask 077
export Bot__KeyFile="$(mktemp)"
openssl rand -hex 32 > "$Bot__KeyFile"
export Bot__Username=your_demo_bot
printf '%s\n' "$Bot__KeyFile"
```

Укажите настоящее имя тестового бота без @. Передайте путь к тому же защищённому файлу процессу Python. Не передавайте Telegram token API. Для локального Kestrel экспортируйте публичный сертификат командой `dotnet dev-certs https -ep "$HOME/eduflow-local.crt" --format PEM`. Используйте доверенный HTTPS origin без пути. Не отключайте проверку сертификата.

Во втором терминале из корня проекта выполните команды ниже. Укажите выведенный выше путь в BOT_KEY_FILE.

```bash
cd telegram-bot
python3.12 -m venv /tmp/eduflow-venv
source /tmp/eduflow-venv/bin/activate
python -m pip install -r requirements.txt
python -m pip check
export API_BASE_URL=https://localhost:5001
export SSL_CERT_FILE="$HOME/eduflow-local.crt"
export BOT_KEY_FILE=/path/to/key
read -rs -p 'Test bot token: ' BOT_TOKEN
export BOT_TOKEN
python main.py
```

Для публично доверенного сертификата не задавайте SSL_CERT_FILE. Запускайте один экземпляр polling без webhook. Бот не использует OIDC. При выключении остановите Python и снимите настройки Bot у API. Для замены ключа поменяйте файл на обеих сторонах. Старые кнопки перестанут работать. В Docker используйте отдельный HTTPS endpoint и монтируйте секреты только во время запуска.

Без токена выполните `bash scripts/codex/check.sh` из корня. Проверка использует фиктивный update и подписанные запросы к тестовому API с временной БД. Сценарий показа приведён в [UNIVERSITY_MVP](../docs/UNIVERSITY_MVP.md).

### Транспорт T0

Для API обязательны раздельные подключения [ConnectionStrings__Bot и ConnectionStrings__BotJob](../docs/DATABASE.md#t0--telegramtransport) и HTTPS. Закройте `/internal/bot/*` от публичного прокси. Если убрать файл сервисного ключа на всех репликах API, новые запросы и выдача задач остановятся. Уже выданное задание может быть отправлено.

Один consumer передаёт события в `updates` последовательно. Сервер возвращает updateId и accepted или rejected. Без подтверждённой привязки ответ в Telegram не отправляется. Повтор запроса заново подписывается. Worker получает одну задачу через `deliveries/claim` на 60 секунд, отправляет сообщение и повторяет `deliveries/ack` с тем же токеном при потере ответа. При 409 аренда больше не действует. После сбоя между отправкой и фиксацией ack Telegram может показать повторное сообщение. Ошибки сети и 5xx получают экспоненциальную задержку со случайным разбросом, 429 учитывает retry_after. После восьми попыток задание переходит в Dead. Команд ручного повтора в T0 нет.
