# Инварианты Kouki

Источник: AGENTS.md до T135 (раздел «Инварианты», строки 71–119). Формулировки инвариантов —
дословно из AGENTS.md; якоря на код добавлены при переносе (T135).

1. **Задачу создаёт только `modules/kouki-module-tasks/src/Kouki.Tasks/TaskFactory.cs`.** Ни в команде, ни в приёме, ни в
   эндпоинте не собирай `TaskRecord` руками: разъедется статус, приоритет и заголовок.
   Первичные теги пишутся `ITagStore.AddAsync` в той же транзакции, что и задача (это делает
   `TaskIntakeService`), а не отдельной вставкой из хоста.
- Код: `modules/kouki-module-tasks/src/Kouki.Tasks/TaskFactory.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/TaskIntakeService.cs`, `Kouki.Kagedama.Contracts/TaskTags.cs:18` (ITagStore); тесты: `../kouki-integration-tests/tests/Kouki.IntegrationTests/IntakeTests.cs`, `../kouki-integration-tests/tests/Kouki.IntegrationTests/TagIntakeTests.cs`.

2. **Источник — только `TaskSources.*`** (`api`, `telegram`, `voice`, `station`, `dashboard`,
   `mcp`, `command`). Строку из запроса валидируй `TaskSources.IsKnown` и отвечай 400 со
   списком допустимых. Никаких `"api"` литералами.
- Код: `Kouki.Kagedama.Contracts/ITaskStore.cs:76` (TaskSources.IsKnown); тест: `modules/kouki-module-tasks/tests/Kouki.Tasks.Tests/IntakeRequestPolicyTests.cs`.

3. **Статусы и приоритеты — только `TaskStatuses.*` / `TaskPriorities.*`.**
   «Открытая задача» — это `TaskStatuses.IsOpen(status)`, не `== "new"`.
- Код: `Kouki.Kagedama.Contracts/ITaskStore.cs:6` (TaskStatuses), `:50` (TaskPriorities); тест: `Kouki.Tests/TaskTreeStoreTests.cs`.

4. **Вердикт классификатора нельзя перезаписывать.** Если фраза пришла с подсказкой сессии
   (`intent=add_task|ask`), в журнал пишется `hinted_intent`, а `intent/score/confident`
   остаются тем, что сказал классификатор. Это датасет для будущей модели — портить нельзя.
- Код: `Kouki.Yasabi/IntentResult.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/TaskIntakeService.cs` (запись hinted_intent), `Kouki.Kagedama.Contracts/ClassificationJournal.cs`; тест: `../kouki-integration-tests/tests/Kouki.IntegrationTests/IntakeTests.cs`.

5. **Запись, которая трогает больше одной таблицы, идёт через `IUnitOfWork.RunAsync`.**
   Хранилища принимают `SqliteSession` и не открывают своих соединений: иначе задача, журнал
   и действие окажутся в разных транзакциях.
- Код: `Kouki.Kagedama.Contracts/Work.cs` (IUnitOfWork), `Kouki.Kagedama.Data/SqliteSession.cs`.

6. **Хосты собирают DI через `KoukiHosting.AddKoukiCore(new KoukiHostSettings { … })`** и
   инициализируются `KoukiHosting.InitializeKouki(provider, "api"|"mcp")`. Путь к базе по
   умолчанию — `KoukiHosting.DefaultDatabasePath()`, не свой.
- Код: `Kouki.Kagedama/Hosting/KoukiHosting.cs` (AddKoukiCore / InitializeKouki / DefaultDatabasePath).

7. **Чтение и запись по HTTP и MCP — через команды** (`list_tasks`, `patch_task`,
   `complete_task`, `list_actions`, `list_classifications`, `label_classification`),
   а не прямо в хранилища из хоста. Исключения — `GET /api/tasks/{id}` и
   `GET /api/reminders/due` (одна запись / выборка «что пора»); рядом — комментарий,
   почему это чтение мимо команды. Новый такой эндпоинт — только с таким комментарием.
   Хост MCP поэтому получает в конструктор только `TaskIntakeService`, `IRouter` и
   `IContextRegistry`: если ему понадобилось хранилище, значит операция забыла команду.
   **С T144 наружу (в UI/скрипты) читаем только через `/api/hooks/*`**; параметризованные
   чтения и записи — `POST /api/command`. Предметные эндпоинты модулей — только для служебных
   клиентов, не для дашборда.
- Код: `Kouki.Kagedama.Api/Api/ApiEndpoints.cs`, `Kouki.Kagedama.Api/Api/HookEndpoints.cs`, `Kouki.Kagedama.Mcp/KoukiMcpTools.cs`; исключения — `GET /api/tasks/{id}`, `GET /api/reminders/due`.

8. **Авторизация fail-closed.** Пустой `Kouki:Token` — это ошибка запуска, а не «без пароля».
   Открытый режим — только явный `Kouki:AllowAnonymous=true`. С T144 `/api/*` закрыт по
   умолчанию: открыты только `/api/health` (точное совпадение) и префиксы из
   `Kouki:PublicPaths`; `/api/hooks*` публичным не становится. Не-`/api` (статика) открыта.
- Код: `Kouki.Kagedama.Api/Auth/TokenAuthMiddleware.cs`, `Kouki.Kagedama.Api/KoukiServerOptions.cs`.

9. **Команды описываются атрибутом на классе-обработчике**, не на DTO:
   `[Command("name", Description=…, Category=…, Example=…)] public class Handler : ICommandHandler<Cmd>`.
   Опасное действие помечай `RequiresConfirmation = true`; хост обязан дать `ICommandConfirmation`.
- Код: `Kouki.Mugura/Attributes/CommandAttribute.cs`, `Kouki.Mugura/Handlers/ICommandHandler.cs`.

10. **Фразу не режем.** Интент либо распознан целиком, либо фраза уходит в разбор как есть.
    Убирать «запиши задачу» из текста нельзя — это часть текста, который человек сказал.
    Исключение — метки `#тег`/`[тег]` в режиме `extract`: тег это метка, а не часть
    формулировки, и их вырезание разрешено (`TagParser.Split`).
- Код: `modules/kouki-module-tasks/src/Kouki.Tasks/TagParser.cs` (Split); тест: `../kouki-integration-tests/tests/Kouki.IntegrationTests/TagIntakeTests.cs`.

11. **Никаких магических чисел.** Порог — `IntakeOptions.ConfidenceThreshold` (дефолт 0.75),
    лимиты — из `KoukiServerOptions`/`IntakeRequestPolicy`, приоритет — `TaskPriorities.Default`.
- Код: `modules/kouki-module-tasks/src/Kouki.Tasks/IntakeOptions.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/IntakeRequestPolicy.cs`, `Kouki.Kagedama.Contracts/ITaskStore.cs:50` (TaskPriorities).

12. **Человеку — человеческий текст.** Внешние ошибки (Telegram, HTTP, SQL) не уходят
    в чат как `ex.Message`: хост разбирает код ответа и берёт текст из
    `IntakeReplyFormatter`/`Describe`; сам `ex.Message` остаётся в логах.
- Код: `Kouki.Kagedama.Bot/IntakeReplyFormatter.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/TextLanguage.cs:59` (Describe).

13. **Правила приёма живут в `modules/kouki-module-tasks/src/Kouki.Tasks/IntakeRequestPolicy.cs`.** Пустой текст,
    лимит длины, источник по умолчанию и закрытый список интентов (`SessionIntents`)
    проверяются там, а не в эндпоинте, MCP-инструменте или боте; порог для поля
    `confident` берётся из `TaskIntakeService.ConfidenceThreshold`, а не из `IOptions`.
- Код: `modules/kouki-module-tasks/src/Kouki.Tasks/IntakeRequestPolicy.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/SessionIntents.cs`, `modules/kouki-module-tasks/src/Kouki.Tasks/TaskIntakeService.cs`; тест: `modules/kouki-module-tasks/tests/Kouki.Tasks.Tests/IntakeRequestPolicyTests.cs`.

14. **Версия пакета задаётся только в `Directory.Packages.props`.** В `csproj` —
    `<PackageReference Include="…" />` без `Version`: иначе версии `Microsoft.Extensions.*`
    снова разойдутся по проектам (и один и тот же `Logging` приедет дважды).
- Код: `Directory.Packages.props`; проверка: `grep -rn "Version=" --include=*.csproj .` пуст (кроме оговорённых исключений).

## Гарды и дверь чтения (T144)

Три правила, которые проверяются тестами (`Kouki.Tests/ApiAuthTests.cs`,
`Kouki.Tests/PluginHost/CommandGuardTests.cs`, `Kouki.Tests/PluginHost/HooksTests.cs`) и
описаны в банке (`../kouki-knowledge/docs/core/hooks.md`):

- **Хук — только чтение.** `GET /api/hooks/{hook}` не меняет состояние; голова конверта —
  правила ядра, тело `data` — стабильный контракт модуля (несовместимое изменение — `version + 1`).
  `snapshot` обязан менять `seq` при изменении `data` (иначе ETag/304 отдаст старое тело).
- **Поверхности команд — единственный способ открыть команду наружу.** Без
  `[CommandSurface]` команда `Internal` и не видна ни `POST /api/command` (`Api`), ни MCP
  (`Mcp`). `ICommandAccessPolicy` подключена в Api/Mcp (`AddCommandGuards`): host вызывает всё,
  чужой модуль — только `Public`, иначе `command_forbidden`.
- **Модуль не ходит в предметные эндпоинты другого модуля.** Обмен — интерфейсы в
  `Contracts` и DI; данные наружу — хуком; параметризованное чтение/запись — командой.
  `SharedAssemblyPolicy` держит общие сборки ядра (`Yasabi`, `Un`, `Kagedama.Transport`,
  `Kagedama.Data`, `Kotae`, `Kagedama`, `Adapters.Console`) в default ALC; дубль имени команды
  (между модулями или внутри модуля) — модуль `failed` `duplicate_command:<name>`, хост жив.
