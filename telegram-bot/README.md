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
