# Разработка

## Требования

- .NET 10 SDK (`dotnet --list-sdks` должен показать 10.x).
- Для документации — `docfx` (инструмент ставится отдельно: `dotnet tool install -g docfx`).

## Структура решения

```
Kouki.Mugura/          ядро команд: атрибуты, реестр, фабрика, валидаторы, диспетчер, роутеры
Shimi/                 абстракции среды выполнения и контексты
Adapters.Console/      консольные адаптеры
Kouki.Kagedama.Contracts/    интерфейсы данных, статусы, исходы (без зависимостей)
Kouki.Kagedama.Data/         SQLite-хранилище
Kouki.Kagedama/              композиция: KoukiHosting, пути, транспорт
Kouki.Tasks/                 модуль задач: приём фразы, команды задач
Kouki.Reminders/             модуль напоминаний
Kouki.Questions/             модуль вопросов: ответы, голос, аудио
Kouki.Journal/               модуль журнала
Kouki.Dashboard/             модуль дашборда: статика веб-панели
Kouki.Kagedama.Api/          HTTP-хост: приём, задачи, журнал, голос, дашборд
Kouki.Kagedama.Mcp/          MCP-сервер stdio для агента
Kouki.Kagedama.Bot/    Telegram-бот
Kouki.Tests/           xUnit-тесты
```

## Как добавить команду

1. DTO — обычный `record`, реализующий `Kouki.Mugura.Commands.ICommand`:

```csharp
public sealed record OpenFileCommand([property: Required] string? Path) : ICommand;
```

2. Обработчик с атрибутом `[Command]` **на самом обработчике** (реестр ищет атрибут на типе,
   реализующем `ICommandHandler<T>`):

```csharp
[Command("open-file", Description = "Открыть файл", Category = CommandCategory.FileOperations)]
public sealed class OpenFileHandler : ICommandHandler<OpenFileCommand>
{
    public Task<JsonNode> HandleAsync(OpenFileCommand command, IExecutionContext? context = null, CancellationToken ct = default)
        => Task.FromResult<JsonNode>(new JsonObject { ["path"] = command.Path });
}
```

3. Зарегистрировать сборку:

```csharp
services.AddMugura(typeof(OpenFileHandler).Assembly);
```

4. Вызвать:

```csharp
var result = await router.RouteAsync("open-file", JsonNode.Parse("""{"path":"README.md"}"""), context);
```

Ограничения DTO проверяются атрибутами DataAnnotations (`[Required]`, `[StringLength]`, `[Range]`).
Валидатор `DataAnnotationsValidator<T>` регистрируется автоматически (`TryAddScoped`).

## Тесты

```bash
dotnet test Kouki.Tests/Kouki.Tests.csproj
```

Покрыто: реестр и атрибуты, фабрика из JSON, валидация, диспетчер и скоупы, роутер
(ошибки/контекст/исключения), `DelegatingRouter`, защита `ConsoleFileSystem` от выхода
за корень, `ConsoleTerminal`, `ConsoleContextBuilder`.

## Сборка без доступа к nuget.org

Пакеты берутся из локального кеша `~/.nuget/packages`. В ограниченных окружениях
(например, песочница без named pipes) многонодовый MSBuild падает молча — используйте:

```bash
dotnet restore <project> -m:1 -nodeReuse:false
dotnet build <project> --no-restore -m:1 -nodeReuse:false
```

`dotnet test` в такой песочнице может не запуститься (VSTest testhost вызывает
`OpenProcess`); обходной путь — раннер, вызывающий `[Fact]`-методы через рефлексию. Раннер
живёт **вне репозитория** (в воркспейсе это `_scratch\testrun`) и запускается так:

```powershell
dotnet _scratch\testrun\bin\Debug\net10.0\Kouki.Tests.Runner.dll
```

Он исполняет только `[Fact]`; `[Theory]` не запускается — цикл пишите внутри `[Fact]`.
И ещё: раннер держит свою копию `Kouki.Tests.dll`, поэтому после добавления новых тестов
его надо пересобрать (`dotnet build _scratch\testrun\testrun.csproj`), иначе новые тесты
просто не попадут в прогон. Если раннера нет — соберите такой же: консольный проект с
`ProjectReference` на `Kouki.Tests`, обход типов сборки и вызов методов с
`Xunit.FactAttribute`.

## Правила репозитория

Контракты и границы изменений описаны в `AGENTS.md` (для агентов и людей) и
`CONTRIBUTING.md` (рабочий цикл, definition of done). Перед правкой контрактов — туда.
