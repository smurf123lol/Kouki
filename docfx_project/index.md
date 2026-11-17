# Kouki — платформа для оркестрации команд

Kouki — это набор библиотек для создания автоматизированных систем, AI-агентов и голосовых ассистентов.

## Основные проекты

- **Kouki.Mugura** — ядро оркестрации команд: реестр, фабрика DTO, валидация, диспетчер, роутеры.
- **Kouki.Shimi** (`Shimi.csproj`) — абстракции окружения (`IFileSystem`, `ITerminal`, `IStateStore`, `ITelemetryLogger`) и подсистема контекстов выполнения.
- **Kouki.Adapters.Console** — готовые консольные адаптеры (`ConsoleFileSystem`, `ConsoleTerminal`) и DI-расширение `AddConsoleAdapters()`.
- **Kouki.Tasks / Kouki.Reminders / Kouki.Questions / Kouki.Journal / Kouki.Dashboard** — модули предметки: задачи, напоминания, вопросы, журнал и статика дашборда.
- **Kouki.Tests** — xUnit-тесты (реестр, фабрика, валидация, роутер, адаптеры, потокобезопасность).
- **Kouki.Kagedama.Api / Kouki.Kagedama.Mcp / Kouki.Kagedama.Bot** — точки входа: HTTP-хост с дашбордом, MCP-сервер для агента, Telegram-бот.

## Документация

- [Архитектура](docs/architecture.md)
- [Датафлоу и типизация](docs/dataflow.md)
- [Руководство по разработке](docs/guides/development.md)
- [Роутеры](docs/guides/routers.md)
- [Примеры](docs/examples/kagedama)
- [API Справочник](api/)

## Быстрый старт

```csharp
services.AddMugura(typeof(Kouki.Tasks.Commands.AddTaskHandler).Assembly);
services.AddShimiContext();

var router = provider.GetRequiredService<IRouter>();
var result = await router.RouteAsync("list_tasks", null, context);
```

Создайте хендлер с атрибутом `[Command]`, зарегистрируйте через `AddMugura` и вызывайте `IRouter.RouteAsync`. Подробнее — в руководстве по разработке.
