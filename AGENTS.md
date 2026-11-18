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
Kouki.Un               — распознавание речи (sherpa-onnx, включается флагом сборки)
Kouki.Adapters.Console — адаптеры окружения (консоль: файлы, терминал)
Kouki.Yasabi           — понимание фразы: правила, журнал вердиктов, маршрут «интент → команда»
Kouki.Kagedama.Contracts — интерфейсы данных (без зависимостей вообще)
Kouki.Kagedama.Data    — SQLite: задачи, журнал, действия, состояние
Kouki.Tasks            — модуль задач: команды задач, приём фразы, заголовки и теги (`AddTasks()`)
Kouki.Reminders        — модуль напоминаний: команды напоминаний и разбор времени (`AddReminders()`)
Kouki.Questions        — модуль вопросов: команда ответа, голосовой приём и аудио (`AddQuestions()`)
Kouki.Journal          — модуль журнала: команды чтения журналов, разметка и выгрузка датасета (`AddJournal()`)
Kouki.Dashboard        — модуль дашборда: статика веб-панели и её раздача (`DashboardStaticFiles`)
Kouki.Kagedama         — только композиция: `KoukiHosting` (AddKoukiCore/InitializeKouki),
                         `KoukiPaths`, `Transport` (ApiMapping/Responses), `ConsoleContextBuilder`;
                         ProjectReference на модули у неё нет, сборки команд передают хосты
Kouki.Kagedama.Api / .Mcp / Kouki.Kagedama.Bot — хосты (composition root: `AddKoukiCore` + `Add<Module>()`)
```

Правила: `Contracts` не ссылается ни на что; `Data` и `Yasabi` ссылаются на `Contracts`;
ядро (`Shimi`, `Mugura`, `Un`, `Adapters.Console`) не знает про предметку; модуль
(`Kouki.Tasks`, `Kouki.Reminders`, `Kouki.Questions`, `Kouki.Journal`; `Kouki.Dashboard` —
исключение, ему нужен только ASP.NET Core) ссылается на `Shimi`, `Mugura` и `Contracts`
(а `Kouki.Tasks` ещё и на `Yasabi` — разбор фразы), но не на другой модуль;
обмен между модулями — только через интерфейсы в `Contracts` (`ITaskIntake`, `ITaskFactory`)
и DI; хосты не содержат бизнес-логики — только транспорт, регистрацию модулей и `AddKoukiCore`.
Сборки команд задают хосты явно в `KoukiHostSettings.CommandAssemblies`: композиция модулей
не знает, пустой список — ошибка запуска (`AddKoukiCore`), чтобы команды не исчезали молча.

## Граница ядра: Mugura — библиотека, а не приложение

`Kouki.Mugura` — переносимая механика команд. Её должны уметь взять в проект, где нет ни
задач, ни SQLite, ни журнала, ни нашего HTTP. Поэтому:

- **в `Kouki.Mugura` не появляются предметные типы**: задачи, журналы, интенты, «приём фраз».
  Механика (`[Command]`, `ICommandHandler<>`, `ICommandValidator<>`, `ICommandFactory`,
  `ICommandDispatcher`, `IRouter`/`StaticRouter`, `DelegatingRouter`) — да; «наша предметка» — нет.
- **команда создаётся в проекте-потребителе.** В этой сборке потребители — модули предметки
  (`Kouki.Tasks`/`Reminders`/`Questions`/`Journal`, плюс библиотека `Kouki.Yasabi` для разбора
  фразы); в чужом продукте — его собственный проект. Ядро при этом не меняется вообще.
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

## Плагин-модули (T139)

Модуль может жить **отдельным репозиторием** (`kouki-module-<id>`) и грузиться хостом из
`/opt/kouki/modules` — тогда `Kouki.slnx` и `Kouki.Tests` не трогаются вообще.

- Контракт — `IKoukiModule` в `Kouki.Kagedama.Contracts/Modules/` (`Id`, `Version`, `ApiVersion`,
  `CommandAssemblies`, `ConfigureServices`); загрузчик — `Kouki.PluginHost` (`PluginLoader.Load()`
  до регистрации ядра, `ApplyServices()` после; `WebModuleEndpoints.MapAll` для веб-эндпоинтов,
  падение модуля не роняет хост — он уходит в `failed` и виден в `health.modules`).
- Раскладка `<id>/<version>/` + `module.json`; `Kouki:ModulesPath` (default `/opt/kouki/modules`),
  `Kouki:EnabledModules` (пин `id@1.2.3`), несколько версий — грузится версия с максимальным
  `Version` (`System.Version`, без prerelease-суффиксов).
  `entryAssembly` в манифесте не обязан совпадать с `id`, `.deps.json` — по `entryAssembly`.
- Поверхности команд — атрибут `[CommandSurface(CommandSurfaces.Mcp | CommandSurfaces.Public)]`;
  без него команда `Internal` (только внутри модуля). `Api` — generic `POST /api/command`,
  `Mcp` — `tools/list` через `McpTools` модуля; `Public` — заявка на межмодульные вызовы через
  общий реестр (`ICommandAccessPolicy` в `Contracts`, в хостах пока не подключён — задел);
  `module.json.surfaces` может только сужать. Подтверждение — только явное
  `[Command(..., RequiresConfirmation = true)]`, автоматического «Dangerous/Admin ⇒ подтверждение» нет.
- DI — общий контейнер: `ConfigureServices` идемпотентен, ядро не перекрывается (host wins).
- Инструкция целиком — `../kouki-knowledge/docs/modules/how-to-create.md`.

## Где что менять

| Нужно | Куда идти |
| --- | --- |
| новая команда | в модуль предметки: `Kouki.Tasks/Commands/*`, `Kouki.Reminders/Commands/*`, `Kouki.Questions/Commands/*`, `Kouki.Journal/Commands/*`, тест рядом (`Kouki.Tests`); в чужом продукте — его собственный проект, `Kouki.Mugura` не трогаем |
| новый модуль-плагин | свой репозиторий `kouki-module-<id>` (`IKoukiModule`), деплой в `/opt/kouki/modules`; в `Kouki.slnx`/`Kouki.Tests` не добавлять — инструкция `../kouki-knowledge/docs/modules/how-to-create.md` |
| новый тип декоратора роутера (удалённый, с контекстами) | наследник `DelegatingRouter` в проекте-потребителе, не правка `StaticRouter` |
| новый источник (телеграм, панель…) | `TaskSources` + валидация на границе |
| новый HTTP-эндпоинт | `Kouki.Kagedama.Api/Api/ApiEndpoints.cs` + DTO в `ApiContracts.cs`; бизнес-логику — в модуль |
| статика дашборда | `Kouki.Dashboard/wwwroot` |
| новый MCP-инструмент | `Kouki.Kagedama.Mcp/KoukiMcpTools.cs` + дескриптор в `Tools` |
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
  на модуль-плагин: плагины грузятся `Kouki.PluginHost` из `/opt/kouki/modules`.

## Гигиена файлов

- Временные файлы, логи, БД-стенды — только в `_scratch/` в корне воркспейса
  (Windows: `Z:\_scratch`, сервер: `/srv/kouki-workspace/_scratch`).
  В корне воркспейса и в корне репозитория ничего временного не оставлять.
- `bin/`, `obj/`, `models/`, `*.sqlite`, `station-audio/` — в `.gitignore`; проверить перед
  коммитом, что в индекс не попали.
- `docfx_project/_site` и `docfx_project/api` — сгенерированные, в индекс не возвращать.

## Что обновлять вместе с кодом

Изменение поведения — это не только код:

1. `notes-updated\Архитектура\Архитектурная заметка.md` и `notes-updated\Архитектура\датафлоу и типизация.md`
   (воркспейс) — как устроено сейчас;
2. `notes-updated\Задачи Kouki.md` — статус задачи (✅/🟡/⛔) и дата;
3. `README.md` — разделы, которые читает новый человек;
4. `docfx_project/docs/architecture.md` и `dataflow.md` — если менялись контракты.
5. `../kouki-knowledge` — пересобрать банк (`bash ../kouki-knowledge/tools/build-bank.sh`), если менялись заметки или контракты; зеркало `src/notes` не править руками.

## Подробные правила

- **Инварианты** (14 штук, дословно) → `docs/invariants.md`.
- **Сборка и тесты** (офлайн-окружение, `--artifacts-path`, раннер Windows) → `docs/build-and-test.md`.
- **Порядок работы** (шесть шагов, роли и ревью, worktree, спецификация, сервер/DSH) → `docs/workflow.md`.
- **Банк знаний** (собранный docfx-сайт из этих правил и заметок) → `../kouki-knowledge` (`bash tools/build-bank.sh`).
