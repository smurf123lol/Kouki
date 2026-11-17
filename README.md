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
| `Kouki.Un` | Слух: `ISpeechTranscriber` и `SherpaSpeechTranscriber` (sherpa-onnx, Whisper, офлайн) под флагом сборки; без флага — заглушка `UnavailableSpeechTranscriber`. |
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
`GET /api/actions?taskId=&limit=`, `GET /api/context`, `POST /api/voice` (WAV, см. раздел «Голос»),
`GET /api/classifiers`, `POST /api/classify` (сравнение роутеров), `POST /api/transcribe` (только WAV → текст).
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
`POST /api/voice`. Здесь, на сервере, для неё уже есть всё: приём WAV,
распознавание sherpa-onnx, интент, команды, журнал. Сквозная проверка голоса
без платы — `tools/Kouki.SpeechLab` (`roundtrip` синтезирует фразу и прогоняет
её через тот же распознаватель).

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

## Голос (M4)

`POST /api/voice` принимает WAV **целиком** (PCM 16 бит, моно, 16 кГц) — ровно в таком виде его
отдаёт станция на ESP32-S3, поэтому серверу не нужен ни `multipart`, ни потоковый разбор.
Ответ — тот же приём, что и у текста: распознанный текст, интент, команда и её результат.

```bash
curl -X POST --data-binary "@phrase.wav" \
     -H "Authorization: Bearer $KOUKI_TOKEN" \
     -H "Content-Type: audio/wav" \
     "http://127.0.0.1:5199/api/voice?source=station&intent=add_task"
```

Параметр `intent` — это **сессия**: станция сообщает, что пользователь открыл режим записи
(`add_task`) или режим вопроса (`ask`), и фраза становится задачей/вопросом целиком, без попыток
вырезать из неё «запиши задачу». Из фразы ничего не удаляется никогда: без подсказки её разбирает
классификатор, а если он не уверен — фраза целиком уходит на разбор.
`/api/intake` принимает то же самое полем `"intent"` в теле.

Для `ask` приём сам создаёт задачу-запись (вопрос — это тоже история), а ответ команды кладёт
в `tasks.meta.answer`: заменить заглушку на настоящий ответ можно, не меняя маршрут
«вопрос → задача → ответ».

Порядок внутри: сохранить аудио (если `StoreAudio`) → распознать (`ISpeechTranscriber`) →
`TaskIntakeService.IntakeAsync(text, "voice", intentHint)` → запись в `actions` с длительностью.
Порога на уверенность распознавания нет: sherpa-onnx вероятность не отдаёт, да и решать
«на разбор или нет» должен классификатор интента — он отвечает за смысл фразы.
Если модель всё же отдаст вероятность, она сохранится в `meta.asrConfidence` и в журнале,
но на маршрут не повлияет.

Ограничения и коды: `413` — больше `MaxVoiceBytes` (5 МБ) или дольше `MaxVoiceSeconds` (30 с),
`415` — не WAV/PCM/16 кГц/моно, `422` — речь не распознана, `503` — распознавание не подключено.

Распознавание — `sherpa-onnx` (Whisper, офлайн, без сети). Пакет `org.k2fsa.sherpa.onnx`
подключается флагом, потому что тянет нативные библиотеки под каждую платформу:

```bash
./scripts/fetch-asr-model.ps1                       # whisper-small в models/asr
dotnet build -p:KoukiEnableSherpa=true              # сборка с распознаванием (restore + build одной командой)
Kouki__SpeechModelDirectory=models/asr/sherpa-onnx-whisper-small \
  dotnet Kouki.Kagedama.Api/bin/Debug/net10.0/Kouki.Kagedama.Api.dll --urls http://0.0.0.0:5199
```

Без флага собирается заглушка `UnavailableSpeechTranscriber`: сервер стартует и работает,
`/api/voice` отвечает `503` с текстом причины.

### Синтез речи (`POST /api/speech`)

`POST /api/speech` синтезирует текст в WAV PCM16 моно 16 кГц (формат для воспроизведения на станции):

```bash
curl -X POST "http://127.0.0.1:5199/api/speech" \
     -H "Authorization: Bearer $KOUKI_TOKEN" \
     -H "Content-Type: application/json" \
     -d '{"text":"Задачи на сегодня выполнены","voice":"ru_RU-dmitri-medium"}' \
     --output speech.wav
```

- `text` — обязателен (до 400 символов).
- `voice` — необязателен. Если отсутствует, используется голос по умолчанию из `Kouki:SpeechVoice` (по умолчанию `ru_RU-dmitri-medium`).
- При передаче `voice` имя валидируется (`[A-Za-z0-9._-]`, до 64 символов), сервер ищет подкаталог `vits-piper-<voice>` в `Kouki:SpeechVoiceDirectory`. Неизвестный голос возвращает `400` со списком доступных.
- Каталоги моделей: `vits-piper-ru_RU-irina-medium`, `vits-piper-ru_RU-dmitri-medium`, `vits-piper-ru_RU-denis-medium`.
- Модели кэшируются в памяти с LRU-вытеснением по `Kouki:SpeechMaxLoadedVoices` (дефолт `2`), модель по умолчанию не вытесняется.


### Проверки речи без микрофона

`tools/Kouki.SpeechLab` синтезирует русскую фразу, прогоняет её через тот же распознаватель,
что стоит в сервере, и считает совпадение текста. Это проверка конвейера, а не замер качества:
датасет для обучения так не собирают.

```bash
./scripts/fetch-tts-model.ps1                                     # голос ru_RU-irina в models/tts
dotnet build tools/Kouki.SpeechLab -p:KoukiEnableSherpa=true

# синтез → распознавание → сравнение
dotnet tools/Kouki.SpeechLab/bin/Debug/net10.0/Kouki.SpeechLab.dll roundtrip "Запиши задачу купить хлеб"
#   Сказали: «Запиши задачу купить хлеб»
#   Услышали: «Запиши задачу купить хлеб.»
#   Совпадение: 100 %

# отдельно: WAV для /api/voice и распознавание готового файла
dotnet .../Kouki.SpeechLab.dll say  "Покажи мои задачи" --out phrase.wav
dotnet .../Kouki.SpeechLab.dll hear phrase.wav --lang ru
dotnet .../Kouki.SpeechLab.dll dump Tts      # фактические сигнатуры sherpa-onnx
```

Флаг нужно передавать и `restore`, и `build` — проще одной командой, как выше: обычный
`dotnet restore` без флага перезаписывает `project.assets.json`, и следующая сборка с флагом
падает на «нет типа `OfflineRecognizer`».

В архиве модели лежат обе версии графа (`small-encoder.onnx` и `small-encoder.int8.onnx`).
По умолчанию берётся **int8**: втрое меньше по памяти и заметно быстрее на процессоре,
а текст для короткой фразы тот же. Язык задаётся `Kouki__SpeechLanguage` (по умолчанию `ru`):
на русской речи так и надо оставлять; для проверки на чужом языке поставьте `en`, иначе
Whisper запишет английское в русской транслитерации.

Проверено на живом сервере с `whisper-small` (int8, один CPU-поток):

| Вход | Язык | Результат |
| --- | --- | --- |
| `test_wavs/0.wav` (6,6 с, английский) | `en` | `After early nightfall the yellow lamps would light up here and there the squalid quarter of the brothels.` — совпало с эталоном `trans.txt` |
| тот же файл | `ru` | русская транслитерация («После недели спорта, зелые лампы выживали здесь и там…») — ожидаемо для чужого языка |
| `test_wavs/8k.wav` (8 кГц) | — | `415` «Нужна частота 16000 Гц, а в файле 8000 Гц.» |
| мусорные байты | — | `503` от заглушки (без флага) |

Скорость: 6,6 с речи распознаются за 3,8–4,7 с, включая ленивую загрузку модели при первой фразе.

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

- `docfx_project/docs/architecture.md` — архитектура и слои.
- `docfx_project/docs/dataflow.md` — путь команды от входной точки до хендлера.
- `docfx_project/docs/guides/development.md` — как добавить команду и прогнать тесты.
- `docfx_project/docs/guides/routers.md` — роутеры и декораторы.
- `deploy/README.md` — установка на Linux, обновление, диагностика, резервные копии.
- `docfx_project/docs/security.md` — модель угроз: что защищаем, что осознанно не
  защищено, как запускать безопасно.

## Лицензия

Файл LICENSE в репозитории отсутствует — добавьте его перед публикацией пакетов.
