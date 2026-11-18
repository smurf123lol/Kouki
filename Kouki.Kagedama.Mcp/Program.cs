using System.Reflection;
using Kouki.Kagedama;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Data;
using Kouki.Kagedama.Hosting;
using Kouki.PluginHost;
using Kouki.Kagedama.Mcp;
using Kouki.Mugura.DependencyInjection;
using Kouki.Shimi.Context;
using Kouki.Shimi.DependencyInjection;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Un;
using Kouki.Tasks;
using Kouki.Tasks.DependencyInjection;
using Kouki.Reminders.DependencyInjection;
using Kouki.Questions.DependencyInjection;
using Kouki.Journal.DependencyInjection;
using Kouki.Adapters.Console.DependencyInjection;
using Kouki.Yasabi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// MCP-сервер Kouki: транспорт stdio. В stdout попадают только JSON-RPC ответы,
// поэтому весь лог уходит в stderr.
string? databaseArgument = FindArgument(args, "--database");
string? thresholdArgument = FindArgument(args, "--threshold");

// Настройки как у api: файл appsettings.json рядом с приложением, поверх него
// переменные окружения (Kouki__DatabasePath), поверх — аргументы командной строки.
// Раньше файл лежал в проекте, но не читался: это был мёртвый конфиг.
IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables()
    .Build();

string section = KoukiHostSettings.SectionName;

// Путь к базе: аргумент, затем переменные окружения (своя и стиль конфигурации хоста),
// затем appsettings.json. Относительный путь разрешается от каталога приложения,
// а не от текущего — иначе mcp и api смотрели бы в разные базы.
string databasePath = KoukiPaths.Resolve(
    databaseArgument
        ?? Environment.GetEnvironmentVariable("KOUKI_DATABASE")
        ?? configuration[$"{section}:DatabasePath"],
    "kouki.sqlite",
    "DatabasePath");

double threshold = double.TryParse(
        thresholdArgument ?? Environment.GetEnvironmentVariable("KOUKI_THRESHOLD"),
        out double parsedThreshold)
    ? parsedThreshold
    : double.TryParse(configuration[$"{section}:ConfidenceThreshold"], out double configuredThreshold)
        ? configuredThreshold
        : IntakeOptions.DefaultConfidenceThreshold;

var services = new ServiceCollection();

services.AddLogging(logging =>
{
    logging.ClearProviders();
    logging.AddConsole(options =>
    {
        options.LogToStandardErrorThreshold = LogLevel.Trace;
    });
});

// Ответчик на вопросы: тот же конфиг, что в API (ключ можно задать переменной
// окружения Kouki__Answerer__ApiKey). Без ключа команда ask отвечает заглушкой.
Kouki.Kotae.KotaeOptions answererOptions = new();
configuration.GetSection($"{section}:Answerer").Bind(answererOptions);

// Режим тегов на источник: та же секция Kouki, что и у API (Kouki__TagModeBySource__station=keep).
// Неизвестное значение проверяет AddKoukiCore — хост не поднимется с опечаткой.
string tagMode = configuration[$"{section}:TagMode"] is { Length: > 0 } configuredMode
    ? configuredMode
    : TagModes.Extract;
var tagModeBySource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
configuration.GetSection($"{section}:TagModeBySource").Bind(tagModeBySource);

// Плагин-хост: каталог модулей читается до регистраций, чтобы сборки их команд
// попали в реестр вместе со встроенными (реестр строится в AddKoukiCore, first-wins).
string modulesPath = configuration[$"{section}:ModulesPath"] is { Length: > 0 } configuredModulesPath
    ? configuredModulesPath
    : KoukiHostSettings.DefaultModulesPath;
string[] enabledModules = configuration.GetSection($"{section}:EnabledModules").Get<string[]>() ?? Array.Empty<string>();

PluginLoader pluginLoader = new(new PluginLoaderOptions
{
    ModulesPath = modulesPath,
    EnabledModules = enabledModules,
});
ModulesReport modulesReport = pluginLoader.Load();

// Distinct обязателен: сканирование одной и той же сборки дважды даёт
// «Duplicate command name» в реестре.
Assembly[] commandAssemblies =
[
    .. new[]
    {
        typeof(Kouki.Tasks.Commands.AddTaskHandler).Assembly,
        typeof(Kouki.Reminders.Commands.AddReminderHandler).Assembly,
        typeof(Kouki.Questions.Commands.AskHandler).Assembly,
        typeof(Kouki.Journal.Commands.ListActionsHandler).Assembly,
    }.Concat(modulesReport.CommandAssemblies).Distinct(),
];

// Хранилище, команды и контекст собираются общим слоем: MCP и API в одном процессе
// работают одинаково, различается только транспорт и источник.
// Команды живут в четырёх модулях: задачи, напоминания, вопросы и журнал.
KoukiHostSettings hostSettings = new()
{
    DatabasePath = databasePath,
    ConfidenceThreshold = threshold,
    DefaultSource = TaskSources.Mcp,
    Answerer = answererOptions,
    CommandAssemblies = commandAssemblies,
    ModulesPath = modulesPath,
    EnabledModules = enabledModules,
    TagMode = tagMode,
    TagModeBySource = tagModeBySource,
};
services.AddKoukiCore(hostSettings);
services.AddTasks(new TaskModuleOptions
{
    ConfidenceThreshold = hostSettings.ConfidenceThreshold,
    DefaultSource = hostSettings.DefaultSource,
    TagMode = hostSettings.TagMode,
    TagModeBySource = hostSettings.TagModeBySource,
    IntentLlm = hostSettings.IntentLlm,
});
services.AddReminders();
services.AddQuestions();
services.AddJournal();

// Сервисы модулей — после ядра и модулей Kouki (host wins), отчёт для tools/list.
pluginLoader.ApplyServices(services);
services.AddSingleton(pluginLoader);
services.AddSingleton(modulesReport);

services.AddConsoleAdapters();
services.AddUn();
services.AddSingleton<KoukiMcpTools>();
services.AddSingleton<McpSession>();

using ServiceProvider provider = services.BuildServiceProvider();

ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Kouki.Mcp");
logger.LogInformation("Kouki MCP: база данных {Path}", KoukiHosting.InitializeKouki(provider, "mcp"));

McpSession session = provider.GetRequiredService<McpSession>();
logger.LogInformation("Kouki MCP: сервер готов, жду JSON-RPC в stdin");

// Спецификация MCP: stdio — это UTF-8 без BOM и по одному сообщению в строке.
var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = false, NewLine = "\n" };

await session.RunAsync(stdin, stdout, CancellationToken.None);

static string? FindArgument(string[] arguments, string name)
{
    string prefix = name + "=";

    foreach (string argument in arguments)
    {
        if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return argument[prefix.Length..];
        }
    }

    return null;
}
