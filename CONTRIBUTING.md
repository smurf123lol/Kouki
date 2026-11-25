# Как контрибьютить в Kouki

Коротко: .NET 10, одна SQLite-база, три хоста. Правила контрактов — в [AGENTS.md](AGENTS.md)
(их читают и люди, и агенты); здесь — практика: как собрать, проверить и что считается готовым.

## Быстрый старт

```powershell
git clone <repo> Kouki
cd Kouki
dotnet restore Kouki.slnx -m:1 -nodeReuse:false
dotnet build   Kouki.slnx --no-restore -m:1 -nodeReuse:false
```

Нужен .NET SDK 10.0 (см. `global.json`). NuGet-пакеты — из локального кеша, интернет не обязателен.

### Поднять сервер

```powershell
# ядро (слух — модуль un, см. modules\kouki-module-un: отдельная сборка/включение)
$env:KOUKI_TOKEN = 'ваш-токен'; dotnet run --project Kouki.Kagedama.Api --urls http://127.0.0.1:5300

# с распознаванием: собрать модуль un с пакетом sherpa и включить его в Kouki__EnabledModules
#   modules\kouki-module-un: dotnet build с пакетом sherpa (флаг — в README модуля)
#   на сервере: bash tools/stage-modules.sh --with-sherpa (и EnabledModules=…,un)
```

Токен обязателен: без него сервер не стартует (fail-closed). Для локальной отладки можно
задать `Kouki:AllowAnonymous=true` (env `Kouki__AllowAnonymous=true` или свой
`appsettings.Development.json`), но в коммит это не тащим.

### Тесты

```powershell
# обычный путь (на машине без песочницы)
dotnet test Kouki.Tests\Kouki.Tests.csproj -m:1 -nodeReuse:false

# так гоняются тесты в ограниченном окружении (dotnet test там падает на OpenProcess)
dotnet restore _scratch\testrun\testrun.csproj -m:1 -nodeReuse:false
dotnet build   _scratch\testrun\testrun.csproj --no-restore -m:1 -nodeReuse:false
dotnet _scratch\testrun\bin\Debug\net10.0\Kouki.Tests.Runner.dll
```

Тесты пишем `[Fact]`. `[Theory]` в самописном раннере не исполняется — цикл внутри `[Fact]`.

## Карта проектов

| Проект | Ответственность |
| --- | --- |
| `Kouki.Shimi` | контракты окружения: файлы, терминал, состояние, речь (`ISpeechTranscriber`) |
| `Kouki.Mugura` | команды: атрибуты, реестр, фабрика, диспетчер, роутеры, подтверждения |
| Модуль `un` (внешний репозиторий `modules/kouki-module-un`) | распознавание/синтез речи (sherpa-onnx + заглушки 503); включается `EnabledModules` и флагом sherpa при сборке модуля. В ядре слуха нет (T149) |
| `Kouki.Adapters.Console` | консольные адаптеры и их регистрация |
| `Kouki.Yasabi` | классификация фразы (правила), журнал вердиктов, `IIntentRouter` |
| `Kouki.Kagedama.Contracts` | интерфейсы данных, статусы, приоритеты, источники, исходы |
| `Kouki.Kagedama.Data` | SQLite: сессия, единица работы, четыре хранилища, схема |
| `Kouki.Kagedama` | композиция хостов: `KoukiHosting`, пути, транспорт; предметки нет |
| `Kouki.Kuroishi` | модуль хранения (`modules/kouki-module-kuroishi`): задачи, напоминания, вопросы, `TaskFactory` |
| `Kouki.Ah` | модуль наблюдаемости (`modules/kouki-module-ah`): журналы, разметка, кадры и wake-телеметрия |
| `Kouki.Un` | входной канал (`modules/kouki-module-un`): речь, приём фраз, классификация, ответы `ask` |
| `Kouki.Dashboard` | модуль дашборда: статика веб-панели |
| `Kouki.Kagedama.Api` | HTTP-хост; дашборд подключается модулем `Kouki.Dashboard` |
| `Kouki.Kagedama.Mcp` | MCP-сервер по stdio для агентов |
| `Kouki.Kagedama.Bot` | Telegram-бот |
| `modules\kouki-module-un\tools\Kouki.SpeechLab` | синтез/распознавание для проверок без микрофона (стенд модуля `un`) |

## Как добавить команду

Команда живёт в проекте-потребителе, а не в `Kouki.Mugura`: ядро — это библиотека, которую
можно взять в приложение, где нет ни задач, ни SQLite. В этом репозитории потребители —
модули предметки (`Kouki.Kuroishi`, `Kouki.Ah`, `Kouki.Un`, `Kouki.Module.Obsidian`);
`Kouki.Kagedama` — только композиция хостов, своих команд у неё нет. В отдельном продукте
это будет ваш собственный проект со ссылкой на `Kouki.Mugura` (и, если нужен разбор фразы,
на `Kouki.Yasabi`). Менять ради новой команды `Kouki.Mugura` не нужно.

1. Команда (DTO) + обработчик рядом, в модуле предметки — `modules/kouki-module-kuroishi/src/Kouki.Kuroishi/Commands/`, `modules/kouki-module-ah/src/Kouki.Ah/Commands/` или `modules/kouki-module-un/src/Kouki.Un/Commands/`.
   Новая предметная область — новый модуль (сборка + `Add<Module>()` в общий DI) либо
   отдельный проект-потребитель:

```csharp
public sealed record CountTasksCommand(string? Status = null) : ICommand;

[Command("count_tasks", Description = "Считает задачи по статусу", Category = CommandCategory.Navigation)]
public sealed class CountTasksHandler(ITaskStore store) : ICommandHandler<CountTasksCommand>
{
    public async Task<JsonNode> HandleAsync(CountTasksCommand command, IExecutionContext? context = null, CancellationToken ct = default)
        => new JsonObject { ["count"] = (await store.ListAsync(command.Status, 500, ct)).Count };
}
```

2. Регистрация — в `Add<Module>()` этого модуля: `services.AddMugura(typeof(Handler).Assembly)`.
   Хосты (Api/Mcp) дополнительно перечисляют сборки модулей в
   `KoukiHostSettings.CommandAssemblies`; пустой список роняет запуск (`AddKoukiCore`),
   иначе команды молча исчезнут из реестра (см. `AGENTS.md`, «Где что менять»).
3. Валидация — атрибутами на свойствах DTO (`[Required]`, `[Range]`), не в обработчике.
4. Тест рядом с потребителем (здесь — `Kouki.Tests`): хотя бы «команда видна в реестре и
   возвращает ожидаемый JSON».
5. Если команда меняет состояние — `RequiresConfirmation = true` и реализация `ICommandConfirmation` в хосте.
6. Если она должна быть доступна агенту — дескриптор в `Kouki.Kagedama.Mcp\KoukiMcpTools.cs`.

## Definition of done

- [ ] `dotnet build Kouki.slnx` — 0 ошибок (предупреждения NU1900 в офлайне допустимы).
- [ ] Тесты зелёные; новые тесты есть на каждый новый контракт.
- [ ] Нет новых литералов статусов/источников/приоритетов — только `*Statuses`/`TaskSources`/`TaskPriorities`.
- [ ] Запись в БД — через хранилища и `IUnitOfWork`, если таблиц больше одной.
- [ ] Обновлены `README.md` и банк знаний (`../kouki-knowledge`); после правок —
      `bash ../kouki-knowledge/tools/build-bank.sh`.
- [ ] В заметках воркспейса отмечен статус задачи (доска Vikunja и `../kouki-knowledge/docs/process/closed-tasks.md`).
- [ ] В индекс не попали `bin/`, `obj/`, `models/`, `*.sqlite`, аудио.

## Логи и отладка

- HTTP-запросы: `Microsoft.AspNetCore.HttpLogging` (метод, путь, статус, длительность).
- Приём фразы пишет строку в `actions` (тип, команда, исход, длительность, ошибка) — это первый
  источник при разборе «почему задача не создалась».
- Журнал разбора (`classifications`) — второй: там вердикт классификатора, подсказка сессии,
  уверенность и текст. Он же датасет — не затирай его.
- Если модуль `un` собран без пакета sherpa (или stage без `--with-sherpa`), `/api/transcribe` и `/api/speech` отвечают 503, а причина — в стартап-логе `UnLifecycle`; пересборка — `bash tools/stage-modules.sh --with-sherpa`.

## Коммиты

Формат: `тип(область): короткое описание` — `fix(mic)`, `feat(tasks)`, `docs(agents)`, `test(mcp)`.
Один коммит — одно изменение поведения. Сгенерированные файлы и стенды в коммит не входят.