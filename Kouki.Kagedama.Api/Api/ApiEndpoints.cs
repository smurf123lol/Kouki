using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Api;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Transport;
using Kouki.Mugura.Registry;
using Kouki.PluginHost;
using Kouki.Shimi.Context;
using Kouki.Yasabi;
using Microsoft.Extensions.Options;
using MuguraRouter = Kouki.Mugura.Dispatcher.IRouter;

namespace Kouki.Kagedama.Api.Api;

/// <summary>
/// HTTP-эндпоинты ядра: health, generic-команда, окружение и прошивка.
/// Доменные эндпоинты (задачи, напоминания, вопросы, журнал, дашборд) отдают модули
/// через <c>IKoukiWebModule.MapEndpoints</c>.
/// </summary>
public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapKoukiApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // health отдаёт и состояние плагинов: без этого «модуль не загрузился»
        // видно только в логах, а мониторинг видит зелёный сервис.
        endpoints.MapGet("/api/health", (IServiceProvider services) =>
        {
            ModulesReport? modules = services.GetService<ModulesReport>();

            return Results.Ok(new
            {
                status = "ok",
                service = "Kagedama.api",
                utc = DateTimeOffset.UtcNow,
                modules = modules is null
                    ? Array.Empty<object>()
                    : modules.Modules.Select(module => (object)new
                    {
                        id = module.Id,
                        version = module.Version?.ToString(),
                        status = module.Status.ToString().ToLowerInvariant(),
                        lifecycle = module.Lifecycle.ToWireName(),
                        error = module.Error,
                    }).ToArray(),
            });
        });

        // Всё, что ниже, ограничено по частоте: health оставлен без лимита, чтобы мониторинг
        // не упирался в 429, когда кто-то другой выедает квоту.
        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");

        api.MapGet("/api/classifiers", (IClassifierCatalog catalog) => Results.Ok(new { classifiers = catalog.Names }));
        api.MapGet("/api/context", contextHandler);
        api.MapGet("/api/firmware", firmwareInfoHandler);
        api.MapGet("/api/firmware/image", firmwareImageHandler);
        api.MapPost("/api/command", commandHandler);

        endpoints.MapHookEndpoints();

        return endpoints;
    }

    /// <summary>
    /// Исполняет команду с поверхностью <see cref="CommandSurfaces.Api"/> через один
    /// generic-маршрут (T139 §2.6). Гейт fail-closed: команда без флага <c>Api</c> в
    /// <c>[CommandSurface]</c> (или скрытая ограничением <c>surfaces</c> из module.json)
    /// этим маршрутом не исполняется, даже если её хендлер найден в реестре.
    /// Опасные команды проходят через <c>ICommandConfirmation</c> роутера.
    /// </summary>
    /// <param name="request">Имя команды и аргументы.</param>
    /// <param name="registry">Реестр команд: по нему определяется владелец и поверхность.</param>
    /// <param name="router">Маршрутизатор команд: исполняет команду как обычно.</param>
    /// <param name="httpContext">Текущий запрос: в его контейнере живёт отчёт модулей.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task<IResult> commandHandler(
        CommandRequest request,
        CommandRegistry registry,
        MuguraRouter router,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            return Results.BadRequest(new { error = "Поле command обязательно." });
        }

        CommandEntry? entry = registry.GetEntry(request.Command.Trim());
        if (entry is null)
        {
            return Results.NotFound(new { error = $"Неизвестная команда '{request.Command}'." });
        }

        ModulesReport? modules = httpContext.RequestServices.GetService<ModulesReport>();
        CommandSurfaces declared = CommandSurfaceCatalog.GetSurfaces(entry.HandlerType);
        CommandSurfaces effective = ModuleSurfacePolicy.Effective(
            declared, modules?.ManifestSurfacesOf(entry.HandlerType.Assembly));

        if ((effective & CommandSurfaces.Api) == 0)
        {
            return Results.NotFound(new
            {
                error = $"Команда '{entry.Name}' недоступна через API: её поверхность не включает Api.",
            });
        }

        JsonNode? result = await router
            .RouteAsync(entry.Name, request.Args, context: null, cancellationToken)
            .ConfigureAwait(false);

        return Results.Json(result);
    }

    /// <summary>
    /// Что за окружение исполняет команды: имя контекста и объявленные сервисы.
    /// Нужно и человеку, и агенту — чтобы понимать, чего в этом окружении нет.
    /// </summary>
    private static IResult contextHandler(IContextRegistry registry)
    {
        IExecutionContext? context = registry.GetDefaultContext();

        if (context is null)
        {
            return Results.Ok(new { name = (string?)null, services = Array.Empty<string>() });
        }

        return Results.Ok(new
        {
            name = context.Name,
            services = context.DescribeServices(),
            fileSystem = context.FileSystem.GetType().Name,
            terminal = context.Terminal.GetType().Name,
            stateStore = context.StateStore.GetType().Name,
            hasServiceProvider = context.Services is not null,
        });
    }

    private static IResult firmwareInfoHandler(
        string? current,
        KoukiServerOptions options)
    {
        // мимо команды Mugura: опрос метаданных бинарных образов прошивок станции (OTA), нет состояния домена
        var (status, info) = FirmwareService.GetLatestFirmware(current, options);
        return status switch
        {
            FirmwareCheckStatus.NotConfigured => Results.NotFound(new { error = "firmware-not-configured" }),
            FirmwareCheckStatus.NotFound => Results.NotFound(new { error = "firmware-not-found" }),
            FirmwareCheckStatus.Success when info is not null => Results.Ok(info),
            _ => Results.NotFound(new { error = "firmware-not-found" }),
        };
    }

    private static IResult firmwareImageHandler(
        string? version,
        HttpContext httpContext,
        KoukiServerOptions options)
    {
        // мимо команды Mugura: потоковая отдача бинарного файла прошивки из файловой системы напрямую клиенту, нет логики домена
        var (status, stream, sha256, _) = FirmwareService.TryOpenFile(version, options);
        if (status == FirmwareCheckStatus.NotConfigured)
        {
            return Results.NotFound(new { error = "firmware-not-configured" });
        }

        if (status == FirmwareCheckStatus.NotFound || stream is null)
        {
            return Results.NotFound(new { error = "firmware-not-found" });
        }

        httpContext.Response.Headers.ETag = $"\"{sha256}\"";
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.File(stream, "application/octet-stream", enableRangeProcessing: false);
    }
}
