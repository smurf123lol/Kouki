# AGENTS.md — правила работы с репозиторием Kouki

Адресовано человеку и агенту: здесь только то, что нельзя узнать из кода за минуту и что
ломается чаще всего при генерации изменений. Архитектура — в `docfx_project/docs/`,
состояние работ — в заметках воркспейса (`notes-updated\Задачи Kouki.md`).

## Что это за проект

Kouki — ядро голосового/текстового ассистента: разбирает фразу в интент, превращает его в
команду, хранит задачи и журнал разбора в SQLite. Наверху три хоста (API, MCP, Telegram-бот),
внизу — общая сборка DI. Прошивка станции живёт в отдельном репозитории `kouki-station`.

## Граф зависимостей (нарушать нельзя)

```
Kouki.Shimi            — контракты окружения (файлы, терминал, состояние, речь)
Kouki.Mugura           — команды: атрибуты, реестр, фабрика, диспетчер, роутеры
Kouki.Adapters.Console — адаптеры окружения (консоль: файлы, терминал)
Kouki.Yasabi           — понимание фразы: правила, журнал вердиктов, маршрут «интент → команда»
Kouki.Kagedama.Contracts — интерфейсы данных и контракт модуля `IKoukiModule` (без `ProjectReference`; единственный пакет — DI.Abstractions для `ConfigureServices`)
Kouki.Kagedama.Data    — SQLite: задачи, журнал, действия, состояние
Kouki.PluginHost       — загрузчик модулей: `PluginLoader`, `ModulesReport`, `IKoukiWebModule`
Kouki.Kagedama.Transport — DTO/ApiMapping ответов (Contracts + Yasabi), общая библиотека хостов и модулей
Kouki.Kagedama         — только композиция: `KoukiHosting` (AddKoukiCore/InitializeKouki),
                         `KoukiPaths`, `ConsoleContextBuilder`; ProjectReference на модули у неё нет
Kouki.Kotae           — ответчик на вопросы (Gemini/OpenAI/disabled); refs только `Contracts`, `AddKotae` — в композиции
Kouki.Kagedama.Api / .Mcp / .Bot — хосты (composition root: `AddKoukiCore` + загрузка модулей)
```

> Модули предметки (`tasks`, `reminders`, `questions`, `journal`, `dashboard`, `obsidian`, `telemetry`, `un`) — **вне этого
> репозитория**: отдельные репозитории в `../modules/kouki-module-<id>`. В графе ядра их нет; связь
> односторонняя — модуль ссылается на библиотеки ядра, ядро на модуль — никогда.
> Слух (`/api/transcribe`, `/api/speech`, sherpa-onnx) — модуль `un`, в ядре его нет (T149).

Правила: `Contracts` не имеет `ProjectReference` (единственный пакет — `DI.Abstractions` для
`ConfigureServices`); `Data` ссылается на `Contracts`; `Yasabi` — на `Contracts`, `Mugura` и
`Shimi`; `Kagedama.Transport` — на `Contracts` и `Yasabi`; ядро (`Shimi`, `Mugura`,
`Adapters.Console`, `PluginHost`) не знает про предметку. Модуль (`modules/kouki-module-<id>`)
ссылается только на ядро: `Shimi`, `Mugura`, `Kouki.Kagedama.Contracts`, а при веб-эндпоинтах —
ещё `PluginHost` (+ `FrameworkReference Microsoft.AspNetCore.App`); `tasks` дополнительно на
`Yasabi`, модули строят DTO через `Kagedama.Transport`. На другой модуль ссылаться нельзя —
обмен только через интерфейсы в `Contracts` (`ITaskIntake`, `ITaskFactory`, `IModuleHostSettings`)
и DI. Хосты не содержат бизнес-логики — только транспорт, `AddKoukiCore` и загрузку модулей.

**Сборки команд — из загрузчика, а не из хоста.** `KoukiHostSettings.CommandAssemblies`
больше не перечисляют хосты руками: `Program.cs` берёт `modulesReport.CommandAssemblies`
(команды приносят модули). Пустой список **допустим**: ядро стартует без модулей, реестр
команд пуст, `/api/command` отвечает 404 — это штатное состояние, а не ошибка запуска.

## Граница ядра: Mugura — библиотека, а не приложение

`Kouki.Mugura` — переносимая механика команд. Её должны уметь взять в проект, где нет ни
задач, ни SQLite, ни журнала, ни нашего HTTP. Поэтому:

- **в `Kouki.Mugura` не появляются предметные типы**: задачи, журналы, интенты, «приём фраз».
  Механика (`[Command]`, `ICommandHandler<>`, `ICommandValidator<>`, `ICommandFactory`,
  `ICommandDispatcher`, `IRouter`/`StaticRouter`, `DelegatingRouter`) — да; «наша предметка» — нет.
- **команда создаётся в проекте-потребителе.** В этой сборке потребители — репозитории модулей
  (`modules/kouki-module-<id>`, плюс библиотека `Kouki.Yasabi` для разбора фразы); в чужом
  продукте — его собственный проект. Ядро при этом не меняется вообще.
- **вариации транспорта — декораторы, а не правки ядра.** «Удалённый роутер», «роутер с
  логикой контекстов» (изначальные идеи `RemoteRouter`/`MushiRouter`) делаются наследником
  `DelegatingRouter` в проекте-потребителе: `StaticRouter` остаётся простым исполнителем.
- **проверка переносимости — ссылки.** У `Kouki.Mugura` в `.csproj` единственная
  `ProjectReference` — `Shimi`. Если там появился `Kouki.Kagedama.*`, `Kouki.Yasabi` или
  `Kagedama.*`, это дефект архитектуры, а не удобство.

Практическое следствие для агента: прежде чем класть тип в `Kouki.Mugura`, спроси себя —
«это понадобится проекту, у которого нет задач?» Если нет, тип живёт выше (в модуле
или в самом продукте).

**Отдельная сборка `Ubusuna` растворена в T133.** Консольные адаптеры — проект
`Kouki.Adapters.Console` (`AddConsoleAdapters()`), конструктор контекстов — `ConsoleContextBuilder`
в `Kouki.Kagedama/Hosting`; адаптеры окружения не обрастают прикладными понятиями.

## Плагин-модули (T139, T142)

**Плагин-хост обязателен.** Ядро не содержит предметки: все восемь модулей (tasks, reminders,
questions, journal, dashboard, obsidian, telemetry, un) живут отдельными репозиториями в
`../modules/kouki-module-<id>` и грузятся `Kouki.PluginHost` из stage-каталога или
`/opt/kouki/modules`. В `Kouki.slnx` и `Kouki.Tests` модулей нет — ядро собирается и тестируется
**без них** (`dotnet build Kouki.slnx`, `dotnet test Kouki.Tests`).

- Контракт — `IKoukiModule` в `Kouki.Kagedama.Contracts/Modules/` (`Id`, `Version`, `ApiVersion`,
  `CommandAssemblies`, `ConfigureServices`); загрузчик — `Kouki.PluginHost` (`PluginLoader.Load()`
  до регистрации ядра, `ApplyServices()` после; `WebModuleEndpoints.MapAll` для веб-эндпоинтов,
  падение модуля не роняет хост — он уходит в `failed` и виден в `health.modules`).
- **Жизненный цикл (T146): один механизм — `IModuleLifecycle`** (`Kouki.Kagedama.Contracts/Modules/`,
  `StartAsync`/`StopAsync`). Хосты (Api/Mcp/Bot) вызывают `ModuleLifecycleHost.StartAllAsync` после
  `builder.Build()` и до `WebModuleEndpoints.MapAll`, остановку — в обратном порядке
  (`ApplicationStopping`); порядок старта — порядок загрузки модулей (`ModulesReport`), таймаут шага —
  30 с (`Kouki:ModulesLifecycleTimeoutSeconds`). Ошибка/таймаут старта → модуль `failed`
  (`lifecycle_start: <Type>: <Message>`), хост жив; эндпоинты/MCP-инструменты failed-модуля не
  публикуются, его команды отвечают `command_forbidden`, хуки — `503 hook_unavailable`. Состояние
  (`pending|starting|running|failed|stopping|stopped`) видно в `health.modules[].lifecycle` и
  `modules.info[].lifecycle` (входит в `seq`). `IHostedService`/`BackgroundService` в модулях
  **запрещены** — модуль уходит в `failed` (`hosted_service_forbidden`). Инструкция —
  `../kouki-knowledge/docs/modules/how-to-create.md` §2.3.
- Раскладка `<id>/<version>/` + `module.json`; `Kouki:ModulesPath` (default `/opt/kouki/modules`),
  `Kouki:EnabledModules` (пин `id@1.2.3`), несколько версий — грузится версия с максимальным
  `Version` (`System.Version`, без prerelease-суффиксов).
  `entryAssembly` в манифесте не обязан совпадать с `id`, `.deps.json` — по `entryAssembly`.
- Поверхности команд — атрибут `[CommandSurface(CommandSurfaces.Mcp | CommandSurfaces.Public)]`;
  без него команда `Internal` (только внутри модуля). `Api` — generic `POST /api/command`,
  `Mcp` — `tools/list` через `McpTools` модуля; `Public` — межмодульные вызовы через общий
  реестр (`ICommandAccessPolicy` подключена в `AddCommandGuards`; host вызывает всё, чужой
  модуль — только `Public`, иначе `command_forbidden`);
  `module.json.surfaces` может только сужать. Подтверждение — только явное
  `[Command(..., RequiresConfirmation = true)]`, автоматического «Dangerous/Admin ⇒ подтверждение» нет.
- Раскладка репозитория модуля: `modules/kouki-module-<id>/` — `src/Kouki.<Id>/`,
  `tests/Kouki.<Id>.Tests/`, `.slnx`, `Directory.Build.props`/`Directory.Packages.props`,
  `module.json` (`id`, `version`, `apiVersion`, `entryAssembly`, `entryType` — без `entryType`
  хост не создаст экземпляр и модуль уйдёт в `failed`). `ProjectReference` — только
  `../../Kouki/<lib>.csproj` (путь задаётся свойством `KoukiRoot`); сборка модуля требует
  чекаута ядра рядом.
- Публикация в stage: `bash tools/stage-modules.sh [--stage <dir>]` собирает все
  `modules/kouki-module-*` (Release, `publish`) и раскладывает `<stage>/<id>/<version>/`;
  shared-сборки ядра в stage не кладутся (берутся из default ALC). Деплой:
  `bash deploy/deploy-all-modules.sh [--keep-old]` (stage + `deploy-module.sh` для каждого
  модуля, хост перезапускается отдельно). Живой смоук — `Kouki__ModulesPath=<stage>`,
  `Kouki__EnabledModules=tasks,reminders,questions,journal,dashboard,obsidian,telemetry,un`.
  Слух работоспособен только если stage собран с `--with-sherpa` (иначе модуль `un` отдаёт 503-заглушки).
- Правки модуля — в репозитории модуля, коммит там же; `Kouki.slnx`, `Kouki.Tests` и ядро
  не трогаются. Сквозные тесты ядро+модули — в `../kouki-integration-tests`.
- DI — общий контейнер: `ConfigureServices` идемпотентен, ядро не перекрывается (host wins);
  исключение — коллекции: `IHookProvider`, `ICommandHandler<>`, `ICommandValidator<>` копятся из
  всех модулей (`PluginLoader.IsMultiRegistration`), а `IModuleLifecycle` переносится с ключом =
  `id` модуля (`ModuleLifecycleHost` резолвит его по ключу). `IHostedService` в модулях запрещён.
- Инструкция целиком — `../kouki-knowledge/docs/modules/how-to-create.md`.

## Хуки: единственная дверь чтения (T144)

Внешние клиенты (дашборд, скрипты, станция) читают данные **только** через `GET /api/hooks` и
`GET /api/hooks/{hook}`; прямые предметные эндпоинты модулей для чтения наружу не используются.
Голова конверта — правила ядра, тело (`data`) — модуля; формат, ETag/304, коды ошибок и
страницы хуков — `../kouki-knowledge/docs/hooks/README.md`, архитектура —
`../kouki-knowledge/docs/core/hooks.md`.

- Хук объявляется в `module.json` → `capabilities.hooks.provide`; дескриптор — `IHookModule.Hooks`
  (отдельный интерфейс, `IKoukiModule` не менялся), провайдер — `IHookProvider`; читатель чужого
  хука — `IHookReader` (только при `capabilities.hooks.read`, DI-ключ — id модуля, caller-id `module:<id>`).
- Хостовые хуки `system.health` (ttl 15 с) и `modules.info` (ttl 5 с) объявляет Api-хост
  (`Kouki.Kagedama.Api/Api/HostHooks.cs`), readers `["host"]` — модулям недоступны; MCP-хост
  хостовых хуков не отдаёт.
- `snapshot` обязан менять `seq` при изменении `data` (у штатных провайдеров `seq` — хеш тела);
  `append` двигает `nextCursor`;
  клиент опрашивает не чаще `ttlMs` (эталон — дашборд: `POLL_FLOOR_MS = 1000` + `If-None-Match`).
- Параметризованные чтения и любые записи — `POST /api/command` (публичная поверхность
  `Api`); `?confirm=true` — только для команд с `RequiresConfirmation`.
- MCP: `tools/list` = 3 builtin (`kouki_context`, `hooks_list`, `hook_read`) + модульные
  инструменты; `kouki_telemetry` теперь модульный инструмент телеметрии: вход `{kind?, since?, limit?}`,
  ответ `{kind, count, items}` (не прежняя сводка по часам).

## Гарды ядра (T144 П2)

- **`/api/*` fail-closed.** Открыты только `/api/health` (точное совпадение) и префиксы из
  `Kouki:PublicPaths`; не-`/api` (статика) открыта. `/api/hooks*` публичным не становится.
- **`ICommandAccessPolicy` подключена** в Api/Mcp (`AddCommandGuards`): host вызывает всё,
  чужой модуль — только команды с `Public`, иначе `command_forbidden`; `Internal` наружу не светится.
- **`SharedAssemblyPolicy`** держит общими `Kouki.Yasabi`, `Kouki.Kagedama.Transport`,
  `Kouki.Kagedama.Data`, `Kouki.Kotae`, `Kouki.Kagedama`, `Kouki.Adapters.Console` — приватные
  копии в stage ломают DI, их быть не должно.
- **Дубли имён команд** (между модулями или внутри модуля) → модуль `failed`
  с `duplicate_command:<name>`; хост продолжает старт, ошибка видна в `health.modules`.

## Где что менять

| Нужно | Куда идти |
| --- | --- |
| новая команда | в репозиторий модуля: `modules/kouki-module-<id>/src/Kouki.<Id>/Commands/*`, тест рядом (`tests/Kouki.<Id>.Tests`); в чужом продукте — его собственный проект, `Kouki.Mugura` не трогаем |
| новый модуль-плагин | свой репозиторий `../modules/kouki-module-<id>` (`IKoukiModule` + `entryType` в `module.json`), stage/deploy — `tools/stage-modules.sh`/`deploy/deploy-all-modules.sh`; в `Kouki.slnx`/`Kouki.Tests` не добавлять — инструкция `../kouki-knowledge/docs/modules/how-to-create.md` |
| новый тип декоратора роутера (удалённый, с контекстами) | наследник `DelegatingRouter` в проекте-потребителе, не правка `StaticRouter` |
| новый источник (телеграм, панель…) | `TaskSources` + валидация на границе |
| HTTP-эндпоинт модуля (задачи/напоминания/вопросы/журнал) | в репо модуля: `src/Kouki.<Id>/Web/<Id>WebEndpoints.cs` (`MapEndpoints` из `IKoukiWebModule`); хост оставляет `/api/health`, `/api/command`, `/api/context`, `/api/classifiers`, `/api/firmware*` |
| слух: `/api/transcribe`, `/api/speech` (T149) | только в репо модуля `un`: `../modules/kouki-module-un/src/Kouki.Un/Web/SpeechWebEndpoints.cs`; сборка с `-p:KoukiEnableSherpa=true` (или `bash tools/stage-modules.sh --with-sherpa`), без пакета — 503-заглушки; запрос/ответ — типы модуля, доступность — `Shimi/ServiceAbstractions/ISpeechAvailability.cs` |
| новый эндпоинт ядра | `Kouki.Kagedama.Api/Api/ApiEndpoints.cs` + DTO рядом с эндпоинтом в `Kouki.Kagedama.Api/Api/` (T150: `Requests.cs`, `FirmwareContracts.cs`); бизнес-логику — в модуль |
| wake-телеметрия и аудит сэмплов (T145, T147) | только в репо модуля telemetry: `../modules/kouki-module-telemetry/src/Kouki.Telemetry/Web/WakeTelemetryWebEndpoints.cs` (`/api/v1/telemetry/*`, страница `/telemetry/review`); DTO и интерфейс `IWakeTelemetryStore` — тоже в модуле (`src/Kouki.Telemetry/WakeTelemetryContracts.cs`), в ядре wake-типов нет — старые таблицы `wake_*` в `kouki.sqlite` не читаются и не пишутся, их удаляют вручную |
| статика дашборда | `../modules/kouki-module-dashboard/src/Kouki.Dashboard/wwwroot` |
| новый хук (дверь чтения) | в репо модуля: дескриптор в `<Id>Module.Hooks` (`IHookModule`), провайдер `IHookProvider` в `ConfigureServices`, `capabilities.hooks.provide` в `module.json`, страница `docs/hooks/<hook>.md` в банке — правила `../kouki-knowledge/docs/hooks/README.md`; хостовые хуки — `Kouki.Kagedama.Api/Api/HostHooks.cs` |
| новый MCP-инструмент | в репо модуля: дескриптор в `<Id>Module.McpTools`, обёртка-команда с `[CommandSurface(CommandSurfaces.Mcp)]`; встроенные ядра — `kouki_context`, `hooks_list`, `hook_read` в `Kouki.Kagedama.Mcp/KoukiMcpTools.cs` (`kouki_telemetry` — в модуле телеметрии) |
| правило классификации | `Kouki.Yasabi/RuleIntentClassifier.cs` (`DefaultRules`) |
| конфигурация | `KoukiServerOptions` (+ `appsettings.json`), секция `Kouki` одна на все хосты |
| схема БД | `Kouki.Kagedama.Data/DatabaseInitializer.cs` (схема идемпотентна) |

## Чего делать нельзя

- Менять `Kouki.Kagedama.Contracts` ради удобства хоста: от этого зависят все.
- Писать в журнал «правильный» интент вместо классификатора (см. инвариант 4).
- Открывать `SqliteConnection` вне `SqliteSession`.
- Логировать токены, пароли и тела с персональными данными.
- Оставлять «временно» отключённые тесты и `catch { }` без лога.
- Добавлять модуль-плагин в `Kouki.slnx`/`Kouki.Tests` или тянуть `ProjectReference` из ядра
  на модуль-плагин: плагины грузятся `Kouki.PluginHost` из stage/`/opt/kouki/modules`.
- Ссылаться из одного репозитория модуля на другой модуль: только ядро и `Contracts`.
- Править модуль в `Kouki/` — его код живёт в `modules/kouki-module-<id>`.
- Возвращать слух в ядро (T149): `/api/transcribe`, `/api/speech`, ссылки на `sherpa-onnx` и
  сборка `-p:KoukiEnableSherpa` — только модуль `un`; ядро собирается без sherpa и отдаёт
  эти маршруты лишь когда загружен модуль `un`.

## Гигиена файлов

- Временные файлы, логи, БД-стенды — только в `_scratch/` в корне воркспейса
  (Windows: `Z:\_scratch`, сервер: `/srv/kouki-workspace/_scratch`).
  В корне воркспейса и в корне репозитория ничего временного не оставлять.
- `bin/`, `obj/`, `models/`, `*.sqlite`, `station-audio/` — в `.gitignore`; проверить перед
  коммитом, что в индекс не попали.
- `docfx_project/_site` и `docfx_project/api` — сгенерированные, в индекс не возвращать.

## Что обновлять вместе с кодом

Изменение поведения — это не только код:

1. `../kouki-knowledge/docs/notes/architecture/Архитектурная заметка.md` и
   `../kouki-knowledge/docs/notes/architecture/датафлоу и типизация.md` — как устроено сейчас;
2. `notes-updated\Задачи Kouki.md` — статус задачи (✅/🟡/⛔) и дата;
3. `README.md` — разделы, которые читает новый человек;
4. `docfx_project/docs/architecture.md` и `dataflow.md` — если менялись контракты.
5. `../kouki-knowledge/docs/...` — документация и спецификации правятся **только в банке**
   (зеркала и синка нет, T153); после правок пересобрать `bash ../kouki-knowledge/tools/build-bank.sh`
   и закоммитить в репозитории банка (`bank: <что>`).

## Подробные правила

- **Инварианты** (14 штук, дословно) → `docs/invariants.md`.
- **Сборка и тесты** (офлайн-окружение, `--artifacts-path`, раннер Windows) → `docs/build-and-test.md`.
- **Порядок работы** (шесть шагов, роли и ревью, worktree, спецификация, сервер/DSH) → `docs/workflow.md`.
- **Документация и спеки** — единственное место: банк знаний `../kouki-knowledge` (docfx; сборка `bash tools/build-bank.sh`, публикация `http://192.168.1.157:5312`; зеркал нет).
