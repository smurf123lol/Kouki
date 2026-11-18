# Kouki

Командный слой для приложений: команды описываются DTO, обработчики — обычные классы,
валидация — DataAnnotations, транспорт (MCP/HTTP/VS) подключается роутером.

> **Правила работы:** контракты и границы изменений — [AGENTS.md](AGENTS.md),
> рабочий цикл и definition of done — [CONTRIBUTING.md](CONTRIBUTING.md).

## Модули

| Проект | Что делает |
| --- | --- |
| `Kouki.Mugura` | Ядро: `[Command]`, `CommandRegistry`, `ICommandFactory`, `ICommandValidator<T>`, `ICommandDispatcher`, `IRouter` / `StaticRouter` / `DelegatingRouter`. |
| `Shimi` (сборка `Kouki.Shimi`) | Абстракции среды выполнения: `IFileSystem`, `ITextFileSystem`, `IJsonFileSystem`, `ITerminal`, `IStateStore`, `ITelemetryLogger`, `ISpeechTranscriber`, `IExecutionContext`, `IContextRegistry`. |
| Модуль `un` (внешний репозиторий `modules/kouki-module-un`) | Слух: `ISpeechTranscriber`/`SherpaSpeechTranscriber` (sherpa-onnx, Whisper, офлайн) и синтез; эндпоинты `/api/transcribe`, `/api/speech`. В ядре слуха нет (T149); сборка модуля — с пакетом sherpa (флаг указан в README модуля), без пакета — заглушки 503. |
| `Kouki.Yasabi` | Понимание: правила интентов (`RuleIntentClassifier`), журнал low-confidence (`IClassificationJournal`), маршрут «фраза → команда» (`IIntentRouter`). |
| `Kouki.Adapters.Console` | Консольные адаптеры (`ConsoleFileSystem`, `ConsoleTerminal`) и DI-расширение `AddConsoleAdapters()`. |
| `Kouki.Kagedama` | Композиция хостов: `KoukiHosting` (`AddKoukiCore`/`InitializeKouki`), `KoukiPaths`, `Transport` (ApiMapping/Responses), `ConsoleContextBuilder`. Предметки не содержит, на модули не ссылается. |
| `Kouki.Tasks` | Модуль задач: приём фразы (`TaskIntakeService`, `IntakeOptions`, `IntakeRequestPolicy`), команды задач (`add_task`, `list_tasks`, …), заголовки и теги; `AddTasks()`. |
| `Kouki.Reminders` | Модуль напоминаний: команды напоминаний и разбор времени (`ReminderTime`, `ReminderTimeZones`); `AddReminders()`. |
| `Kouki.Questions` | Модуль вопросов: команда `ask`, голосовой приём (`VoiceIntakeService`), разбор и хранение аудио; `AddQuestions()`. |
| `Kouki.Journal` | Модуль журнала: команды чтения журналов (`list_actions`, `list_classifications`, выгрузка датасета, телеметрия); `AddJournal()`. |
| `Kouki.Dashboard` | Модуль дашборда: статика веб-панели (`wwwroot`) и её раздача (`DashboardStaticFiles`). |
| `Kouki.Kagedama.Contracts` | Интерфейсы слоя данных без зависимостей: `ITaskStore`, `IActionLog`, `IClassificationJournal` и их записи. |
| `Kouki.Kagedama.Data` | SQLite-хранилище: `SqliteTaskStore`, `SqliteClassificationJournal`, `SqliteActionLog`, `SqliteStateStore`, `DatabaseInitializer`. |
| `Kouki.Kagedama.Api` | HTTP-хост: приём задач, задачи, журнал, bearer-токен. |
| `Kouki.Kagedama.Mcp` | MCP-сервер stdio: 11 инструментов `kouki_*` для агента DeepSeek Harness. |
| `Kouki.Kagedama.Bot` | Telegram-бот: длинный опрос Bot API, отправка фраз в приём, ответ в чат. |
| `dsh-kouki/` | Плагин DeepSeek Harness (JS, без внешних зависимостей): MCP-клиент и те же инструменты. |
| `Kouki.Tests` | xUnit-тесты ядра, роутера, адаптеров, «Ясаби», сервера и бота. |

## Быстрый старт

```csharp
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.DependencyInjection;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using System.Text.Json.Nodes;

public sealed record PingCommand : ICommand;

[Command("ping", Description = "Проверка связи")]
public sealed class PingHandler : ICommandHandler<PingCommand>
{
    public Task<JsonNode> HandleAsync(PingCommand command, IExecutionContext? context = null, CancellationToken ct = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("pong"));
}

var services = new ServiceCollection();
services.AddMugura(typeof(PingHandler).Assembly);

using var provider = services.BuildServiceProvider();
var router = provider.GetRequiredService<IRouter>();

var result = await router.RouteAsync("ping", null, context);
```

`IExecutionContext` передаётся явно либо берётся из `IContextRegistry`
(зарегистрировать: `services.AddShimiContext()` + `registry.SetDefaultContext(...)`).

## Сервер задач (M1)

`Kouki.Kagedama.Api` принимает фразы с телефона, станции или дашборда, понимает интент через
«Ясаби» и отдаёт команду диспатчеру; в SQLite `kouki.sqlite` пишутся задачи (только `add_task`
и фразы «на разбор»), журнал распознавания и журнал действий.

```bash
dotnet run --project Kouki.Kagedama.Api            # http://localhost:5000
curl -X POST http://localhost:5000/api/intake \
     -H "Content-Type: application/json" \
     -d '{"text":"запиши задачу купить хлеб","source":"telegram"}'
```

Эндпоинты: `GET /api/health` (публичный), `POST /api/intake`, `GET /api/tasks`,
`GET|PATCH /api/tasks/{id}`, `GET /api/classifications?taskId={guid}` (фильтр по задаче;
ответ — голый массив, поля `taskId`/`hasAudio`, `audioPath` не отдаётся),
`GET /api/audio/{id:guid}` (200 `audio/wav`, `Cache-Control: private, max-age=3600`;
404 `{"error":"Записи нет."}`; путь берётся только из журнала и обязан лежать внутри
`AudioDirectory`), `POST /api/classifications/{id}/label`,
`GET /api/actions?taskId=&limit=`, `GET /api/context`, `GET /api/classifiers`,
`POST /api/classify` (сравнение роутеров). Предметные эндпоинты (`/api/tasks*`, `/api/reminders*`,
`/api/questions*`, `/api/intake`, журнал, статика дашборда) и `/api/hooks` отдают модули;
приём WAV (`POST /api/voice`) — модуль `questions`, распознавание/синтез
(`POST /api/transcribe`, `POST /api/speech`) — модуль `un` (см. раздел «Слух и голос»).
Авторизация — `Authorization: Bearer <Kouki:Token>`; пустой токен **закрывает** API
(открытый доступ только через `Kouki:AllowAnonymous`).

Настройки — секция `Kouki` в `appsettings.json`: `DatabasePath` (`kouki.sqlite`), `Token`,
`ConfidenceThreshold` (0.75), `StoreAudio`, `AudioDirectory`, `AudioRetentionDays` (30),
`AudioLabeledRetentionDays` (90).

Два срока хранения аудио: обычный (`AudioRetentionDays`, возраст записи) и для размеченного
(`AudioLabeledRetentionDays`, возраст разметки). Размеченное удаляется раньше: датасет оно
уже дало, а голос человека в нём остаётся. `0` отключает соответствующий срок.

Журнал `classifications` пишет **все** классификации, включая низкую уверенность и ошибки, —
это датасет для будущего BERT; нераспознанные фразы попадают в задачи со статусом `needs_review`.

## Telegram-бот (M2)

`Kouki.Kagedama.Bot` — отдельный проект: длинный опрос Bot API, отправка текста в
`POST /api/intake` и короткий ответ в чат. Сторонних пакетов не требует.

```bash
cd Kouki.Kagedama.Bot
dotnet run -- --bot-token=123:ABC --server-url=http://127.0.0.1:5199
```

Токены можно задать в `appsettings.json` (секция `KoukiBot`), переменными окружения
`KOUKI_BOT_TOKEN` / `KOUKI_SERVER_URL` / `KOUKI_SERVER_TOKEN` / `KOUKI_TELEGRAM_API_URL` или
аргументами `--bot-token=`, `--server-url=`, `--server-token=`, `--telegram-api-url=`, `--poll-timeout=`.

Файл читается через `IConfiguration`. Если JSON сломан, бот не стартует с настройками по
умолчанию (с чужим токеном это выглядит как «ничего не работает»), а печатает, какой файл и что
в нём не так, и выходит с кодом **2**.

**Поведение при ошибках.** Bot API отвечает не исключениями, а кодами, и бот их различает:

| Ситуация | Что делает бот |
| --- | --- |
| `409 Conflict` и `getWebhookInfo` показывает установленный webhook | пишет, что бот не может работать вместе с webhook, и выходит с кодом **2** (ждать бесполезно) |
| `409 Conflict` без webhook (второй экземпляр только что перезапустился) | пауза 5 с и повтор |
| `429 Too Many Requests` | пауза по `retry_after` из ответа |
| 5xx или сеть недоступна | backoff 3 → 6 → 12 → 30 с |
| `401/403` от Bot API | «бот не принят: проверьте токен», без бесконечных повторов |

Человеку в чат уходят человеческие тексты («Сервер не принял токен бота…», «Сервер Kouki
ответил ошибкой 503.»), а не `.NET`-исключения: `ex.Message` с телом ответа больше не пересылается.
Текст длиннее `Kouki:MaxTextLength` (2000) обрезается до отправки, и бот об этом сообщает.

Команды задач (M2):

| Интент | Команда | Что делает |
|---|---|---|
| `add_task` | `add_task` | создаёт задачу через диспатчер, `outcome = created` |
| `list_tasks` | `list_tasks` | возвращает последние задачи, ничего не меняя |
| `complete_task` | `complete_task` | закрывает задачу из слота `taskId`; без слота — последнюю открытую |
| `ask` | `ask` | вопрос: задача-запись создаётся приёмом, ответ команды ложится в `meta.answer` (пока заглушка) |

## MCP и плагин `dsh-kouki` (M3)

`Kouki.Kagedama.Mcp` — MCP-сервер поверх stdio (`initialize`, `tools/list`, `tools/call`):
семь инструментов `kouki_add_task`, `kouki_list_tasks`, `kouki_complete_task`,
`kouki_unresolved_classifications`, `kouki_label_classification`, `kouki_task_history`,
`kouki_context`.
Логи пишутся в stderr, в stdout — только JSON-RPC.

```bash
dotnet build Kouki.Kagedama.Mcp/Kouki.Kagedama.Mcp.csproj -m:1 -nodeReuse:false
dotnet Kouki.Kagedama.Mcp/bin/Debug/net10.0/Kouki.Kagedama.Mcp.dll --database=С:\kouki\kouki.sqlite
```

Настройки MCP-хоста читаются в том же порядке, что у HTTP-хоста: аргументы (`--database`,
`--threshold`) → переменные окружения (`KOUKI_DATABASE`, `KOUKI_THRESHOLD`, `Kouki__*`) →
`appsettings.json` рядом с бинарником (секция `Kouki`). Файл копируется при сборке — это
боевой конфиг, а не заготовка.

Правила приёма фразы (`text` пустой/слишком длинный, неизвестный `source`) у API и MCP общие:
`Kouki.Tasks/IntakeRequestPolicy.cs`. При отказе API отвечает `400` с машиночитаемым
`code` (`missing-text`, `text-too-long`, `unknown-source`, `unknown-intent`), MCP —
`isError: true` с тем же текстом.

Плагин `dsh-kouki` поднимает этот процесс как MCP-клиент и регистрирует эти инструменты
в агенте:

```bash
dsh plugin --profile kouki add E:\путь\к\Kouki\dsh-kouki
```

Конфиг плагина: `mcpCommand` (`dotnet`), `mcpArgs` (путь к `Kouki.Kagedama.Mcp.dll`),
`databasePath`, `cwd`, `requestTimeoutMs`. Тесты клиента: `node dsh-kouki/test/mcp-client.test.mjs`
(эмулятор транспорта — реальный `spawn` в песочнице запрещён).

## Станция (M4.3)

Голосовая станция на ESP32-S3 живёт отдельным репозиторием — `kouki-station`
(рядом с этим): прошивка ESP-IDF, запись WAV по кнопке, отправка на
`POST /api/voice` (эндпоинт модуля `questions` — приём WAV в разбор). На сервере для
неё есть всё: приём WAV, распознавание sherpa-onnx (модуль `un`), интент, команды, журнал.
Сквозная проверка голоса без платы — стенд `modules/kouki-module-un/tools/Kouki.SpeechLab`
(`roundtrip` синтезирует фразу и прогоняет её через тот же распознаватель).

**Проверено на живой плате:** прошивка собрана ESP-IDF 5.5.1, залита в
`ESP32-S3-Touch-LCD-1.85C` (COM3), плата поднимает Wi-Fi и шлёт запись на
сервер; сервер отвечает, кладёт фразу в разбор и сохраняет WAV в `audio/`.
## Состояние и контекст (M5.1)

`IStateStore` теперь переживает перезапуск: `SqliteStateStore` пишет JSON в таблицу `state`
той же базы (`key`, `value`, `updated_at`, upsert). Раньше это был `InMemoryStateStore`,
и «память» жила до остановки процесса.

Контекст получил явный доступ к сервисам:

```csharp
var context = new BaseExecutionContext("server", fileSystem, terminal, stateStore, services);
context.AddService<IClock>(clock);              // привязка «здесь и сейчас»
var clock2 = context.GetRequiredService<IClock>("в логе");  // падает с подсказкой, если нет
```

Порядок разрешения: `AddService` → `IServiceProvider`, переданный в конструктор → `null`.
Три «железных» сервиса (`IFileSystem`, `ITerminal`, `IStateStore`) удалить нельзя.
Посмотреть, что видит конкретный контекст: `GET /api/context` или MCP `kouki_context`.

Интерфейсы слоя данных вынесены в `Kouki.Kagedama.Contracts`, поэтому `Kouki.Yasabi` больше
не тянет SQLite, а `Kouki.Kagedama.Data` зависит от контрактов и Shimi. Хранилище подключается
одной строкой — `services.AddKagedamaData(path)` — и регистрирует задачи, оба журнала и состояние.
## Дашборд (M5)

`Kouki.Dashboard/wwwroot` — дашборд без сборки и без npm: `index.html`, `styles.css`,
`app.js`, SVG-иконка и `telemetry/`; раздачу и заголовок `Cache-Control: no-cache` задаёт
`Kouki.Dashboard/DashboardStaticFiles.cs` (`Provider`/`Use`), в выход хоста статика
приезжает транзитивно из модуля. Внешний вид намеренно не «админка»: тёплая
бумажно-чернильная палитра, вертикальный корешок с названием, плитки-таблички со
счётчиками и журнальная вёрстка списка (волосяные линейки, статус в отступе).

Как запустить:

```bash
# токен берётся из конфигурации Kouki:Token (или Kouki__Token), по умолчанию пустой = без токена
dotnet Kouki.Kagedama.Api/bin/Debug/net10.0/Kouki.Kagedama.Api.dll --urls http://127.0.0.1:5199
# открыть http://127.0.0.1:5199/ и вставить токен в поле «bearer-токен»
```

Что есть на экране: счётчики задач/разбора/действий, доска Kanban из пяти колонок
(Inbox, В работе, Ожидание, Готово и свёрнутая «Отменено»): карточки перетаскиваются между
колонками (`POST /api/tasks/{id}/move`) на ширине от 768 px, на телефоне колонки
переключаются вкладками, в карточке — подзадачи чек-листом с созданием на месте и два
действия удаления («с подзадачами» и «оставив подзадачи»);
карточка задачи с таймлайном действий (кто, когда, сколько миллисекунд), разбор уверенности
с разметкой прямо из браузера, ручной приём фразы как «будто из источника», журнал действий
и вкладка «Проверка»: одна фраза через все классификаторы (таблица «интент / уверенность /
порог / модель») плюс загрузка WAV — файл распознаётся через `POST /api/transcribe` и сразу
уходит в сравнение. Это и есть «прогон через разные роутеры»: новый классификатор появляется
в списке сам, как только его зарегистрировали в `AddYasabi`.

Токен закрывает `/api/*` (кроме `/api/health`), страница и статика открыты — иначе браузер
не смог бы загрузить сам дашборд. Токен хранится в `localStorage`.

Тесты статики: `Kouki.Tests/DashboardAssetsTests.cs` — проверяют наличие файлов, дизайн-токены
в CSS и то, что `app.js` не обращается к несуществующим `id`.

## Слух и голос — модуль `un` (T149)

Распознавание (`sherpa-onnx` + Whisper, офлайн) и синтез речи вынесены из ядра в отдельный
репозиторий `modules/kouki-module-un` (модуль `un`): в ядре нет ни проекта слуха,
ни пакета sherpa-onnx, ни эндпоинтов `/api/transcribe` и `/api/speech`.
Приём WAV «фраза → интент → команда» остался эндпоинтом модуля `questions` (`POST /api/voice`).

Эндпоинты модуля `un` (включается `Kouki__EnabledModules=…,un`):

- `POST /api/transcribe` — WAV целиком (PCM 16 бит, моно, 16 кГц) → `{transcript, confidence, durationSec}`;
  400 пустое тело, 413 больше лимита `MaxVoiceBytes`/`MaxVoiceSeconds`, 415 не WAV/не тот формат,
  422 речь не распознана, 503 слух не подключён.
- `POST /api/speech` `{text, voice?}` → WAV PCM16 моно 16 кГц (`audio/wav`);
  400 нет/пустой `text` или неизвестный голос, 503 синтез не подключён.

Модель распознавания грузится лениво при первой фразе: на старте `UnLifecycle` только проверяет
каталоги (`SpeechModelCheck`) и пишет лог, а `lifecycle: running` в health означает
«службы зарегистрированы», а не «модель в памяти». Без пакета sherpa (stage без
`--with-sherpa`) оба эндпоинта отвечают 503-заглушкой — это штатный режим, а не ошибка старта.

```bash
bash tools/stage-modules.sh --with-sherpa   # stage 8 модулей с пакетом sherpa и нативками
bash deploy/deploy-all-modules.sh --keep-old
# Kouki__EnabledModules=tasks,reminders,questions,journal,dashboard,obsidian,telemetry,un
```

Модели качаются скриптами `scripts/fetch-asr-model.ps1` и `scripts/fetch-tts-model.ps1` в
`models/asr` и `models/tts`; каталоги и голос задаются `Kouki__Speech__*` (legacy — `Kouki__Speech*`).
Ручной стенд «синтез → распознавание → сравнение» — `modules/kouki-module-un/tools/Kouki.SpeechLab`
(`roundtrip`, `say`, `hear`, `dump`). Подробности — документация модуля `un` в банке знаний
(`kouki-knowledge`, `docs/modules/un.md`).

## Сборка и тесты

```bash
dotnet restore Kouki.slnx
dotnet build Kouki.slnx -c Release
dotnet test Kouki.Tests/Kouki.Tests.csproj
```

Требуется .NET 10 SDK (`global.json` разрешает любую feature-band 10.0). В окружениях без
доступа к nuget.org сборка возможна только из локального кеша пакетов; при многонодовом
MSBuild в песочнице используйте `-m:1 -nodeReuse:false` для `restore` и `build`.

`Kouki.slnx` собирается целиком: `Kagedama.vs` (расширение Visual Studio) из решения убрано —
оно таргетило `net8.0-windows8.0` и тянуло VS SDK, из-за чего решение не собиралось ни на
Linux, ни офлайн. Библиотеки и тесты собираются отдельно:

```bash
dotnet restore Kouki.Tests/Kouki.Tests.csproj
dotnet build Kouki.Tests/Kouki.Tests.csproj -c Release
dotnet test Kouki.Tests/Kouki.Tests.csproj --no-build -c Release
```

## Развёртывание на сервере

Сервер живёт как служба systemd; артефакт собирается под Linux, установка идемпотентна:

```bash
# на машине с .NET 10 SDK
tools/publish-linux.ps1                   # publish/linux-x64: сервер, bot/, mcp/

# на сервере
sudo bash app/deploy/install.sh app       # пользователь, каталоги, юнит, токен
```

`deploy/` (юнит, `install.sh`, `kouki.env.example`, инструкция по шагам) уезжает внутрь
артефакта публикации, поэтому второй архив на сервер не нужен. Подробности —
`deploy/README.md`.

## Документация

Документация и спецификации живут в банке знаний `../kouki-knowledge` (правило T153:
зеркала нет, правки — только в банке).

- `../kouki-knowledge/docs/core/architecture.md` — архитектура ядра: слои, граф
  зависимостей, регистрация и запуск хоста (`StaticRouter`/`DelegatingRouter`).
- `../kouki-knowledge/docs/notes/architecture/датафлоу и типизация.md` — путь фразы
  от приёма до команды.
- `../kouki-knowledge/docs/core/module-model.md` и
  `../kouki-knowledge/docs/modules/how-to-create.md` — контракт модуля и как добавить
  команду/модуль; тесты — `CONTRIBUTING.md` и `docs/build-and-test.md`.
- `deploy/README.md` — установка на Linux, обновление, диагностика, резервные копии.
- `../kouki-knowledge/docs/notes/server/Сервер Kouki — спецификация.md` (раздел
  «Ограничения и риски») и `../kouki-knowledge/docs/core/invariants.md` — что защищаем,
  что осознанно не защищено, как запускать безопасно.

## Лицензия

Файл LICENSE в репозитории отсутствует — добавьте его перед публикацией пакетов.
