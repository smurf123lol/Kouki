using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Registry;
using Kouki.PluginHost;
using Kouki.Shimi.Context;

namespace Kouki.Kagedama.Mcp;

/// <summary>
/// Инструменты Kouki для MCP-клиентов (DSH-плагин, дашборд, агент).
/// </summary>
/// <remarks>
/// После T142 задачи, напоминания и журнал — модули: их инструменты объявляет
/// <see cref="IKoukiModule.McpTools"/> и отдаёт плагин-хост. Хост оставляет только
/// собственные инструменты: окружение исполнения и телеметрию.
/// </remarks>
public sealed class KoukiMcpTools
{
    /// <summary>
    /// Настройки сериализации ответов: кириллица без \u-эскейпов, camelCase.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private readonly IRouter _router;
    private readonly IContextRegistry _contexts;
    private readonly IHookRegistry? _hooks;
    private readonly IReadOnlyList<McpToolDescriptor> _tools;
    private readonly IReadOnlyDictionary<string, ModuleToolDescriptor> _moduleTools;

    /// <summary>
    /// Создаёт набор инструментов.
    /// </summary>
    /// <param name="router">Маршрутизатор команд.</param>
    /// <param name="contexts">Реестр контекстов исполнения.</param>
    /// <param name="modules">Отчёт плагин-хоста: модульные MCP-инструменты.</param>
    /// <param name="registry">Реестр команд: по нему проверяются поверхности модульных инструментов.</param>
    /// <param name="hooks">Реестр хуков ядра: инструменты <c>hooks_list</c>/<c>hook_read</c>.</param>
    public KoukiMcpTools(
        IRouter router,
        IContextRegistry contexts,
        ModulesReport? modules = null,
        CommandRegistry? registry = null,
        IHookRegistry? hooks = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _hooks = hooks;
        (_tools, _moduleTools) = BuildTools(modules, registry);
    }

    /// <summary>
    /// Встроенные инструменты хоста — без модулей; <see cref="Tools"/> = они же плюс модульные.
    /// </summary>
    public static IReadOnlyList<McpToolDescriptor> BuiltInTools { get; } = new[]
    {
        new McpToolDescriptor(
            "kouki_context",
            "Показывает, в каком окружении исполняются команды: имя контекста и объявленные сервисы (файловая система, терминал, хранилище состояния).",
            Schema(Array.Empty<(string, string, string)>())),
        new McpToolDescriptor(
            "kouki_telemetry",
            "Показывает агрегированную телеметрию обращений к API (число запросов, ошибок, среднее время ответа, объём аудио) за окно в часах.",
            Schema(new[] { ("hours", "integer", "Окно в часах, по умолчанию 24, диапазон 1…168.") })),
        new McpToolDescriptor(
            "hooks_list",
            "Показывает хуки ядра: объявленные дескрипторы (имя, владелец, версия, режим, TTL, кто может читать). Данные хука не отдаются — только контракт.",
            Schema(Array.Empty<(string, string, string)>())),
        new McpToolDescriptor(
            "hook_read",
            "Читает конверт хука ядра: голова (hook/owner/version/mode/generatedAt/seq/nextCursor/hasMore/ttlMs) и свободное тело data. Параметры since/cursor/limit — для ленты.",
            Schema(
                new[]
                {
                    ("hook", "string", "Имя хука из hooks_list."),
                    ("since", "string", "Нижняя граница выборки (для ленты)."),
                    ("cursor", "string", "Курсор следующей страницы (для ленты)."),
                    ("limit", "integer", "Сколько записей вернуть; клампится по дескриптору."),
                },
                required: "hook")),
    };

    /// <summary>
    /// Описание инструментов для <c>tools/list</c>: встроенные и разрешённые модульные.
    /// </summary>
    public IReadOnlyList<McpToolDescriptor> Tools => _tools;

    /// <summary>
    /// Возвращает описание инструмента по имени или <c>null</c>.
    /// </summary>
    /// <param name="name">Имя инструмента.</param>
    public McpToolDescriptor? Find(string name)
    {
        foreach (McpToolDescriptor tool in _tools)
        {
            if (string.Equals(tool.Name, name, StringComparison.Ordinal))
            {
                return tool;
            }
        }

        return null;
    }

    /// <summary>
    /// Собирает список инструментов: встроенные плюс модульные, которые объявили
    /// <see cref="IKoukiModule.McpTools"/> и чья эффективная поверхность содержит
    /// <see cref="CommandSurfaces.Mcp"/>. Ограничение surfaces из module.json сужает
    /// объявленную поверхность — модуль не может расширить её манифестом.
    /// </summary>
    private static (
        IReadOnlyList<McpToolDescriptor> Tools,
        IReadOnlyDictionary<string, ModuleToolDescriptor> ModuleTools) BuildTools(
        ModulesReport? modules,
        CommandRegistry? registry)
    {
        List<McpToolDescriptor> tools = new(BuiltInTools);
        Dictionary<string, ModuleToolDescriptor> moduleTools = new(StringComparer.Ordinal);

        if (modules is null || registry is null)
        {
            return (tools, moduleTools);
        }

        foreach (ModuleInfo module in modules.LoadedModules)
        {
            if (module.Module is null)
            {
                continue;
            }

            foreach (ModuleToolDescriptor descriptor in module.Module.McpTools)
            {
                string commandName = descriptor.Command ?? descriptor.Name;
                CommandEntry? entry = registry.GetEntry(commandName);
                if (entry is null)
                {
                    continue;
                }

                CommandSurfaces declared = CommandSurfaceCatalog.GetSurfaces(entry.HandlerType);
                CommandSurfaces effective = ModuleSurfacePolicy.Effective(declared, module.Surfaces);
                if ((effective & CommandSurfaces.Mcp) == 0)
                {
                    continue;
                }

                if (!moduleTools.TryAdd(descriptor.Name, descriptor))
                {
                    continue;
                }

                tools.Add(new McpToolDescriptor(descriptor.Name, descriptor.Description, descriptor.InputSchema));
            }
        }

        return (tools, moduleTools);
    }

    /// <summary>
    /// Исполняет инструмент и возвращает результат в виде JSON-текста.
    /// </summary>
    /// <param name="name">Имя инструмента.</param>
    /// <param name="arguments">Аргументы вызова.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<string> InvokeAsync(string name, JsonObject? arguments, CancellationToken cancellationToken = default)
    {
        JsonObject args = arguments ?? new JsonObject();

        // Модульный инструмент — обёртка над командой модуля: исполняем её через общий
        // роутер, чтобы подтверждения, контекст и журнал работали как у встроенных.
        if (_moduleTools.TryGetValue(name, out ModuleToolDescriptor? moduleTool))
        {
            JsonNode routed = await _router
                .RouteAsync(moduleTool.Command ?? name, args, _contexts.GetDefaultContext(), cancellationToken)
                .ConfigureAwait(false);

            ThrowIfError(routed);
            return routed.ToJsonString(JsonOptions);
        }

        JsonNode result = name switch
        {
            "kouki_telemetry" or "list_telemetry" => await TelemetryAsync(args, cancellationToken).ConfigureAwait(false),
            "kouki_context" => Context(),
            "hooks_list" => HooksList(),
            "hook_read" => await ReadHookAsync(args, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentException($"Unknown tool '{name}'.", nameof(name)),
        };

        // Команды сообщают о проблеме полем error, а не исключением: для агента это
        // такой же отказ инструмента, как и неизвестный id, — помечаем isError.
        ThrowIfError(result);

        return result.ToJsonString(JsonOptions);
    }

    /// <summary>
    /// Превращает поле <c>error</c> результата команды в исключение: MCP-сессия
    /// отдаст его клиенту как <c>isError: true</c>.
    /// </summary>
    private static void ThrowIfError(JsonNode result)
    {
        if (result is JsonObject payload
            && payload["error"] is JsonNode error
            && error.GetValueKind() == JsonValueKind.String)
        {
            throw new InvalidOperationException(error.GetValue<string>());
        }
    }

    /// <summary>
    /// Окружение исполнения: имя контекста и сервисы, которые он объявляет.
    /// Агент может проверить, есть ли в этом окружении терминал или файловая система,
    /// прежде чем просить команду, которой они нужны.
    /// </summary>
    private JsonNode Context()
    {
        IExecutionContext? context = _contexts.GetDefaultContext();

        if (context is null)
        {
            return new JsonObject
            {
                ["name"] = null,
                ["services"] = new JsonArray(),
                ["hint"] = "Контекст по умолчанию не задан.",
            };
        }

        var services = new JsonArray();
        foreach (string name in context.DescribeServices())
        {
            services.Add(name);
        }

        return new JsonObject
        {
            ["name"] = context.Name,
            ["services"] = services,
            ["fileSystem"] = context.FileSystem.GetType().Name,
            ["terminal"] = context.Terminal.GetType().Name,
            ["stateStore"] = context.StateStore.GetType().Name,
            ["hasServiceProvider"] = context.Services is not null,
        };
    }

    /// <summary>
    /// Хуки ядра: список дескрипторов без данных. Пустой список — штатное состояние
    /// (модулей с хуками нет), а не ошибка.
    /// </summary>
    private JsonNode HooksList()
    {
        var hooks = new JsonArray();
        foreach (HookDescriptor descriptor in _hooks?.Descriptors ?? Array.Empty<HookDescriptor>())
        {
            hooks.Add(new JsonObject
            {
                ["hook"] = descriptor.Name,
                ["owner"] = descriptor.Owner,
                ["version"] = descriptor.Version,
                ["mode"] = descriptor.Mode.ToString().ToLowerInvariant(),
                ["ttlMs"] = descriptor.TtlMs,
                ["auth"] = descriptor.Auth,
                ["readers"] = new JsonArray(descriptor.Readers.Select(reader => (JsonNode?)reader).ToArray()),
                ["docsPath"] = descriptor.DocsPath,
                ["maxLimit"] = descriptor.MaxLimit,
            });
        }

        return new JsonObject { ["hooks"] = hooks };
    }

    /// <summary>
    /// Читает конверт хука от имени хоста. Ошибка ядра (неизвестный хук, запрет
    /// читателю, плохой курсор, невалидный конверт) отдаётся MCP-клиенту как
    /// <c>isError</c> с машинным кодом в тексте.
    /// </summary>
    private async Task<JsonNode> ReadHookAsync(JsonObject args, CancellationToken cancellationToken)
    {
        if (_hooks is null)
        {
            throw new InvalidOperationException("hook_read: реестр хуков в этом хосте не зарегистрирован.");
        }

        if (OptionalString(args, "hook") is not { Length: > 0 } hook)
        {
            throw new ArgumentException("hook_read: обязательный аргумент 'hook' не задан.", nameof(args));
        }

        HookQuery query = new(
            OptionalString(args, "since"),
            OptionalString(args, "cursor"),
            OptionalInt(args, "limit"));

        try
        {
            HookEnvelope envelope = await _hooks
                .ReadAsync(hook, HookCallers.Host, query, cancellationToken)
                .ConfigureAwait(false);

            return JsonSerializer.SerializeToNode(envelope, HookJson.Options)
                   ?? throw new InvalidOperationException("hook_read: конверт хука не сериализуется.");
        }
        catch (HookException exception)
        {
            throw new InvalidOperationException(
                $"hook_read {exception.Code}: {exception.Message}", exception);
        }
    }

    private static string? OptionalString(JsonObject args, string name)
        => args[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private async Task<JsonNode> TelemetryAsync(JsonObject args, CancellationToken cancellationToken)
    {
        int? hours = OptionalInt(args, "hours");

        return await _router.RouteAsync(
            "list_telemetry",
            new JsonObject { ["hours"] = hours },
            _contexts.GetDefaultContext(),
            cancellationToken).ConfigureAwait(false);
    }

    private static int? OptionalInt(JsonObject args, string name)
        => args[name] is JsonValue value && value.TryGetValue<int>(out int number) ? number : null;

    private static JsonObject Schema((string Name, string Type, string Description)[] properties, string? required = null)
    {
        var props = new JsonObject();
        foreach ((string name, string type, string description) in properties)
        {
            props[name] = new JsonObject { ["type"] = type, ["description"] = description };
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["additionalProperties"] = false,
        };

        if (!string.IsNullOrWhiteSpace(required))
        {
            var names = new JsonArray();
            foreach (string name in required!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                names.Add(name);
            }

            schema["required"] = names;
        }

        return schema;
    }
}

/// <summary>
/// Описание MCP-инструмента.
/// </summary>
/// <param name="Name">Имя инструмента.</param>
/// <param name="Description">Что делает инструмент.</param>
/// <param name="InputSchema">JSON-схема аргументов.</param>
public sealed record McpToolDescriptor(string Name, string Description, JsonObject InputSchema);
