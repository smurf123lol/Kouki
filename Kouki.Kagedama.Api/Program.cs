using System.Reflection;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Kouki.Kagedama.Api;
using Kouki.Kagedama.Api.Api;
using Kouki.Kagedama.Api.Auth;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Hosting;
using Kouki.PluginHost;
using Kouki.Mugura.Dispatcher;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Un;
using Kouki.Tasks;
using Kouki.Tasks.DependencyInjection;
using Kouki.Questions;
using Kouki.Reminders.DependencyInjection;
using Kouki.Questions.DependencyInjection;
using Kouki.Journal.DependencyInjection;
using Kouki.Adapters.Console.DependencyInjection;
using Kouki.Dashboard;
using Kouki.Yasabi;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Консоль — единственный канал логов; UTF-8, чтобы русский текст не превращался в мусор.
try
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
}
catch (IOException)
{
    // Перенаправленный вывод может не поддерживать смену кодировки.
}

// Явно только консоль: EventLog в этом окружении недоступен и роняет старт.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
});

// Пути приводятся к абсолютным до регистрации: иначе база, аудио и модель окажутся там,
// где их никто не искал (относительный путь раньше разрешался от текущего каталога процесса).
KoukiServerOptions serverOptions = new();
builder.Configuration.GetSection(KoukiServerOptions.SectionName).Bind(serverOptions);

string configuredDatabase = serverOptions.DatabasePath;
string configuredAudio = serverOptions.AudioDirectory;
string configuredTelemetry = serverOptions.TelemetryDirectory;
string configuredModel = serverOptions.SpeechModelDirectory;

serverOptions.DatabasePath = KoukiPaths.Resolve(
    serverOptions.DatabasePath, "kouki.sqlite", nameof(KoukiServerOptions.DatabasePath), serverOptions.RequireAbsolutePaths);
serverOptions.AudioDirectory = KoukiPaths.Resolve(
    serverOptions.AudioDirectory, "audio", nameof(KoukiServerOptions.AudioDirectory), serverOptions.RequireAbsolutePaths);
serverOptions.TelemetryDirectory = KoukiPaths.Resolve(
    serverOptions.TelemetryDirectory, "telemetry", nameof(KoukiServerOptions.TelemetryDirectory), serverOptions.RequireAbsolutePaths);
serverOptions.SpeechModelDirectory = KoukiPaths.Resolve(
    serverOptions.SpeechModelDirectory, "models", nameof(KoukiServerOptions.SpeechModelDirectory), serverOptions.RequireAbsolutePaths);
serverOptions.SpeechVoiceDirectory = KoukiPaths.Resolve(
    serverOptions.SpeechVoiceDirectory, "models/tts", nameof(KoukiServerOptions.SpeechVoiceDirectory), serverOptions.RequireAbsolutePaths);
serverOptions.IntentModelDirectory = KoukiPaths.Resolve(
    serverOptions.IntentModelDirectory, "models/intent", nameof(KoukiServerOptions.IntentModelDirectory), serverOptions.RequireAbsolutePaths);

// Один экземпляр настроек на всё приложение: и IOptions, и прямой резолв дают уже разрешённые пути.
builder.Services.AddSingleton(serverOptions);
builder.Services.AddSingleton<IOptions<KoukiServerOptions>>(Options.Create(serverOptions));

// Необработанное исключение превращается в JSON-ответ с ProblemDetails и записью в лог,
// иначе клиент видит пустой 500 без объяснения.
builder.Services.AddProblemDetails();

// Ограничение частоты: сервер живёт в локальной сети, но кнопка на станции и автообновление
// дашборда — это регулярный поток. Лимит делится по IP клиента, чтобы станция и дашборд
// не исчерпывали один общий лимит токена.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("api", httpContext =>
    {
        string ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        string auth = httpContext.Request.Headers.Authorization.ToString();
        string key = string.IsNullOrWhiteSpace(auth) ? ip : $"{ip}:{auth}";

        return RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 600,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    });
});

// Каждый запрос — строка в логе (метод, путь, код, длительность). Без этого
// «станция не отвечает» разбирается вслепую: запросы приходят, а в логе тишина.
builder.Services.AddHttpLogging(options =>
{
    options.LoggingFields = HttpLoggingFields.RequestMethod
        | HttpLoggingFields.RequestPath
        | HttpLoggingFields.ResponseStatusCode
        | HttpLoggingFields.Duration;
});

// Порог живёт в одном месте: отсюда его получают и приём, и классификатор, и /api/classify.
double threshold = serverOptions.ConfidenceThreshold;
string databasePath = serverOptions.DatabasePath;

// Ответчик на вопросы (команда ask): провайдер, ключ и модель — из Kouki:Answerer.
// Ключа может не быть — тогда отвечает заглушка, а причина видна в /api/context и логе.
Kouki.Kotae.KotaeOptions answererOptions = new();
builder.Configuration.GetSection($"{KoukiHostSettings.SectionName}:Answerer").Bind(answererOptions);

// Классификатор интентов на языковой модели (Kouki:IntentLlm): по умолчанию выключен,
// потому что правила быстрее; включённый попадает в сравнение, а UseForIntake — в приём.
Kouki.Yasabi.LlmIntentOptions intentLlmOptions = new();
builder.Configuration.GetSection($"{KoukiHostSettings.SectionName}:IntentLlm").Bind(intentLlmOptions);

// API — публичный хост с собственным токеном. Эндпоинт удаления сам проверяет confirm=true
// (§2.5), но это не отменяет проверку в роутере: любая будущая опасная команда в другом
// эндпоинте должна отказать, а не выполниться молча. Detach разрешён, cascade — только с
// confirm=true; остальные опасные команды в API запрещены (fail-closed). MCP и бот это
// поведение не наследуют: там действует RejectAllConfirmation из библиотеки.
// Регистрация — до AddKoukiCore: TryAddSingleton библиотеки не должен её перебить.
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ICommandConfirmation, ApiCommandConfirmation>();
if (!serverOptions.RequestLogEnabled)
{
    builder.Services.AddSingleton<IRequestLog>(NullRequestLog.Instance);
}

// Одна композиция на все хосты: ядро (хранилище, контексты, классификатор)
// и модуль задач (команды задач, приём фразы, заголовки и теги).
// Плагин-хост читает каталог модулей до регистраций: сборки команд модулей должны
// попасть в реестр вместе со встроенными (реестр строится в AddKoukiCore, first-wins).
string modulesPath = builder.Configuration[$"{KoukiHostSettings.SectionName}:ModulesPath"] is { Length: > 0 } configuredModulesPath
    ? configuredModulesPath
    : KoukiHostSettings.DefaultModulesPath;
string[] enabledModules = builder.Configuration
    .GetSection($"{KoukiHostSettings.SectionName}:EnabledModules")
    .Get<string[]>() ?? Array.Empty<string>();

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

KoukiHostSettings hostSettings = new()
{
    DatabasePath = databasePath,
    ConfidenceThreshold = threshold,
    DefaultSource = TaskSources.Api,
    Answerer = answererOptions,
    IntentLlm = intentLlmOptions,
    // Композиция не знает модулей: сборки с командами перечисляет хост.
    CommandAssemblies = commandAssemblies,
    ModulesPath = modulesPath,
    EnabledModules = enabledModules,
    TagMode = serverOptions.TagMode,
    TagModeBySource = new Dictionary<string, string>(serverOptions.TagModeBySource, StringComparer.OrdinalIgnoreCase),
    IntentModelDirectory = serverOptions.IntentModelDirectory,
};
builder.Services.AddKoukiCore(hostSettings);
builder.Services.AddTasks(new TaskModuleOptions
{
    ConfidenceThreshold = hostSettings.ConfidenceThreshold,
    DefaultSource = hostSettings.DefaultSource,
    TagMode = hostSettings.TagMode,
    TagModeBySource = hostSettings.TagModeBySource,
    IntentLlm = hostSettings.IntentLlm,
});
builder.Services.AddReminders();
builder.Services.AddQuestions(new QuestionsModuleOptions
{
    StoreAudio = serverOptions.StoreAudio,
    AudioDirectory = serverOptions.AudioDirectory,
});
builder.Services.AddJournal();
builder.Services.AddConsoleAdapters();

// Сервисы модулей применяются после ядра и модулей Kouki: модуль не перекрывает
// уже зарегистрированные сервисы (first-wins). Отчёт — синглтон: health, generic
// /api/command и tools/list читают из него состояние загрузки.
pluginLoader.ApplyServices(builder.Services);
builder.Services.AddSingleton(pluginLoader);
builder.Services.AddSingleton(modulesReport);

// Голос: без пакета sherpa-onnx работает заглушка (503 на /api/voice),
// с -p:KoukiEnableSherpa=true подключается настоящее распознавание.
// Модели может не быть (свежая установка, чужой сервер): это повод работать
// без распознавания, а не падать на старте — поэтому каталог проверяем до
// регистрации распознавателя. Решение вынесено в SpeechRegistration, чтобы
// четыре ветки регистрации проверялись тестами, а не только руками (T108).
SpeechRegistration.Result speech = SpeechRegistration.AddSpeech(
    builder.Services,
    new SpeechRegistration.SpeechSettings(
        serverOptions.SpeechModelDirectory,
        serverOptions.SpeechLanguage,
        serverOptions.SpeechVoiceDirectory,
        serverOptions.SpeechVoice,
        serverOptions.SpeechMaxLoadedVoices));
string? speechFallbackReason = speech.SpeechFallbackReason;
string? voiceFallbackReason = speech.VoiceFallbackReason;

// Голос: распознавание приходит из Kouki.Un (пока заглушка), склейка — VoiceIntakeService.
// Хранилище аудио и сам приём регистрирует модуль вопросов (AddQuestions с опциями выше).

// Срок хранения аудио — настройка (Kouki:AudioRetentionDays, по умолчанию 30 дней).
builder.Services.AddHostedService<AudioRetentionService>();

builder.Services.AddSingleton(System.Threading.Channels.Channel.CreateUnbounded<string>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true }));
builder.Services.AddHostedService<WakeTelemetryVadWorker>();

WebApplication app = builder.Build();

KoukiServerOptions options = app.Services.GetRequiredService<IOptions<KoukiServerOptions>>().Value;
string initializedDatabase = KoukiHosting.InitializeKouki(app.Services, "server");
app.Logger.LogInformation("Kouki: база данных {Path}", initializedDatabase);
app.Logger.LogInformation(
    "Kouki: аудио {Audio}, модель {Model}, язык {Language}, порог {Threshold}",
    options.AudioDirectory,
    options.SpeechModelDirectory,
    options.SpeechLanguage,
    options.ConfidenceThreshold);

// Относительный путь в конфигурации — не ошибка, но на сервере это почти всегда сюрприз.
LogResolvedPath(app.Logger, nameof(KoukiServerOptions.DatabasePath), configuredDatabase, options.DatabasePath);
LogResolvedPath(app.Logger, nameof(KoukiServerOptions.AudioDirectory), configuredAudio, options.AudioDirectory);
LogResolvedPath(app.Logger, nameof(KoukiServerOptions.TelemetryDirectory), configuredTelemetry, options.TelemetryDirectory);
LogResolvedPath(app.Logger, nameof(KoukiServerOptions.SpeechModelDirectory), configuredModel, options.SpeechModelDirectory);

// Голос может не найтись и в сборке с sherpa: тогда /api/speech отвечает 503,
// а станция и бот работают как раньше — текстом.
if (app.Services.GetService<ISpeechSynthesizer>() is Kouki.Un.UnavailableSpeechSynthesizer)
{
    app.Logger.LogWarning(
        "Kouki: озвучивание ответов выключено — {Reason}. /api/speech будет отвечать 503.",
        voiceFallbackReason ?? "сборка без пакета sherpa-onnx");
}

// Ловушка, на которую уже наступали: обычная сборка (без -p:KoukiEnableSherpa=true)
// перезаписывает assets и тихо оставляет заглушку — станция получает 503 и сообщает
// «распознавание не подключено». Предупреждаем сразу, в момент старта.
if (app.Services.GetService<ISpeechTranscriber>() is Kouki.Un.UnavailableSpeechTranscriber)
{
    if (speechFallbackReason is not null)
    {
        app.Logger.LogWarning(
            "Kouki: распознавание речи выключено — {Reason}. /api/voice будет отвечать 503. " +
            "Скопируйте каталог модели (tokens.txt, *encoder*.onnx, *decoder*.onnx) " +
            "в {Model} или задайте другой Kouki:SpeechModelDirectory.",
            speechFallbackReason,
            options.SpeechModelDirectory);
    }
    else
    {
        app.Logger.LogWarning(
            "Kouki: распознавание речи не подключено — сервер собран без -p:KoukiEnableSherpa=true. " +
            "/api/voice будет отвечать 503. Пересборка: dotnet restore Kouki.Kagedama.Api\\Kouki.Kagedama.Api.csproj " +
            "-p:KoukiEnableSherpa=true && dotnet build Kouki.Kagedama.Api\\Kouki.Kagedama.Api.csproj " +
            "-p:KoukiEnableSherpa=true --no-restore (или tools/run-server.ps1).");
    }
}

// Защита выключена только явно: «забыли токен» — это не разрешение пускать всех.
if (string.IsNullOrWhiteSpace(options.Token) && !options.AllowAnonymous)
{
    throw new InvalidOperationException(
        "Kouki:Token не задан. Укажите bearer-токен в Kouki:Token или явно разрешите открытый API " +
        "через Kouki:AllowAnonymous=true (только для локальной отладки).");
}

app.UseExceptionHandler();

// Заголовки безопасности ставятся раньше остальных: они должны попасть и в статику,
// и в ответы API, включая отказы по токену.
app.Use(async (context, next) =>
{
    IHeaderDictionary headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "DENY";
    headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; media-src 'self' blob: data:; img-src 'self' data:; " +
        "connect-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; " +
        "frame-ancestors 'none'; object-src 'none'";
    await next(context);
});

// Лог запросов идёт первым: он должен видеть и 401, и 503, и статику.
app.UseHttpLogging();

// Лимит ставится после лога (чтобы 429 тоже был виден) и до статики: статику не ограничиваем,
// ограничение висит только на группе /api.
app.UseRateLimiter();

// Дашборд — статика из wwwroot; API остаётся под токеном (см. TokenAuthMiddleware).
string webRoot = new[]
{
    Path.Combine(AppContext.BaseDirectory, "wwwroot"),
    Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
}.FirstOrDefault(Directory.Exists) ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");

// Дашборд собирается без хешей в именах файлов, поэтому браузер не должен держать
// app.js/styles.css в эвристическом кэше: иначе после деплоя новый HTML работает со
// старым скриптом (T78, живой деплой 02.11). Проводка — общая с тестами.
DashboardStaticFiles.Use(app, DashboardStaticFiles.Provider(webRoot));

// Браузер просит /favicon.ico; отдаём SVG-иконку, чтобы не было 404 в логах.
app.Use(async (context, next) =>
{
    if (context.Request.Path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.ContentType = "image/svg+xml";
        context.Response.Headers.CacheControl = DashboardStaticFiles.CacheControl;
        await context.Response.SendFileAsync(Path.Combine(webRoot, "favicon.svg"));
        return;
    }

    await next();
});

app.UseMiddleware<TokenAuthMiddleware>();
app.MapKoukiApi();

// Веб-модули сами добавляют эндпоинты: контракт IKoukiWebModule живёт в плагин-хосте,
// чтобы Kouki.Kagedama.Contracts оставался без зависимости от ASP.NET Core.
foreach (IKoukiWebModule webModule in modulesReport.LoadedModules
             .Select(module => module.Module)
             .OfType<IKoukiWebModule>())
{
    webModule.MapEndpoints(app);
}

app.Run();

static void LogResolvedPath(ILogger logger, string setting, string configured, string resolved)
{
    if (!string.IsNullOrWhiteSpace(configured) && !Path.IsPathRooted(configured))
    {
        logger.LogWarning(
            "Путь {Setting} = '{Configured}' относительный: разрешён от каталога приложения как {Resolved}. " +
            "На сервере задавайте абсолютный путь (Kouki__{Setting}) и включите Kouki:RequireAbsolutePaths.",
            setting,
            configured,
            resolved,
            setting);
    }
}
