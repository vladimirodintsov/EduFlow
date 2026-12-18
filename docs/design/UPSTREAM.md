# Сторонние Skills Anti-Slop

Источник — [miqdadbadjuber/anti-slop 4.1.1](https://github.com/miqdadbadjuber/anti-slop/tree/823aa67efe896817bc6699769dd778f0dea04059/skills), коммит `823aa67efe896817bc6699769dd778f0dea04059`. [Лицензия MIT](../../.agents/skills/antislop/LICENSE) распространяется на все пять каталогов. Для справочников сохранены дополнительные уведомления MIT в [UI](../../.agents/skills/antislop-ui/LICENSE-web-quality-skills) и [Human](../../.agents/skills/antislop-human/LICENSE-web-quality-skills).

Применять только к интерфейсу согласно [AGENTS.md](../../AGENTS.md). Если автоматическое обнаружение недоступно, открыть нужный файл вручную.

| Skill | Назначение |
|---|---|
| [antislop](../../.agents/skills/antislop/SKILL.md) | During при проектировании и реализации |
| [antislop-ui](../../.agents/skills/antislop-ui/SKILL.md) | Визуальная согласованность компонентов |
| [antislop-human](../../.agents/skills/antislop-human/SKILL.md) | Контраст, фокус, клавиатура и состояния |
| [antislop-layoutmobile](../../.agents/skills/antislop-layoutmobile/SKILL.md) | Перестроение, переполнение и сенсорные цели |
| [antislop-pixel](../../.agents/skills/antislop-pixel/SKILL.md) | По необходимости сверять локальные снимки с утверждёнными макетами с учётом поправок MVP |

## Отличия и проверка источника

В пяти SKILL.md сужена область применения, убраны декларации разрешений на инструменты и добавлены ограничения EduFlow. В основном Skill заменены инструкции обновления и выбора глобального режима. В CORE-WEB-VITALS.md убран конечный пробел. При обновлении вручную сверить изменения с закреплённым коммитом и повторить проверку скриптов и лицензий.

Статический просмотр без запуска. Human содержит локальный Python-проверяющий контраста и обработчик MCP через стандартные потоки. MCP не подключён. Pixel содержит инструменты чтения и записи файлов, захвата DOM и сетевых ресурсов через Playwright, запуска дочерних процессов Python и FFmpeg. Использовать только необходимые операции сравнения на синтетических данных в отдельном рабочем каталоге. Не загружать внешние страницы, не перезаписывать оригиналы и не генерировать замену DESIGN.md.

[Список зависимостей Pixel](../../.agents/skills/antislop-pixel/requirements.txt) не фиксирует версии. Pillow, NumPy, SciPy, Playwright с Chromium, OCR и FFmpeg/ffprobe нужны для отдельных операций. Они не добавлены в зависимости EduFlow. Не запускать автоматическую установку. При отсутствии инструментов сообщить, какие измерения не выполнены.
