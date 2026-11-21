using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Kagedama.Api.Api;

/// <summary>
/// HTTP-эндпоинты хуков ядра (T144): список дескрипторов и чтение конверта.
/// </summary>
/// <remarks>
/// <para>
/// Эндпоинты — хостовые: доступны под хостовым токеном (middleware), в
/// <c>Kouki:PublicPaths</c> их добавлять не нужно. Данные хука ядро не интерпретирует:
/// отдаёт конверт как есть после проверки головы.
/// </para>
/// <para>
/// Ответ кэшируется HTTP-клиентом на <c>ttlMs</c>; повторное чтение с тем же ETag
/// получает <c>304</c>. Ошибки — единый конверт <c>{"error":{"code","message"}}</c>.
/// </para>
/// </remarks>
public static class HookEndpoints
{
    /// <summary>Подключает <c>/api/hooks</c> и <c>/api/hooks/{name}</c>.</summary>
    /// <param name="endpoints">Маршруты приложения.</param>
    /// <returns>Те же маршруты для цепочки вызовов.</returns>
    public static IEndpointRouteBuilder MapHookEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");

        // Список — только дескрипторы: ядро публикует контракт хука, а не его данные.
        api.MapGet("/api/hooks", (HttpContext http) =>
        {
            // Реестр разрешаем сами: у хоста без AddHookRegistry не должно быть
            // «выведенного body-параметра» — иначе минимальное API падает ещё до
            // выбора эндпоинта и отвечает 500 на любой маршрут.
            IHookRegistry hooks = http.RequestServices.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host);
            HookListItem[] items = hooks.Descriptors.Select(Describe).ToArray();
            return Results.Json(new HookListResponse(items), HookJson.Options);
        });

        api.MapGet("/api/hooks/{name}", async Task<IResult> (
            string name,
            HttpContext http,
            CancellationToken cancellationToken,
            string? since = null,
            string? cursor = null,
            int? limit = null,
            bool force = false) =>
        {
            try
            {
                bool isForce = force || http.Request.Headers.CacheControl.ToString().Contains("no-cache", StringComparison.OrdinalIgnoreCase);
                IHookRegistry hooks = http.RequestServices.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host);
                HookEnvelope envelope = await hooks.ReadAsync(
                    name,
                    HookCallers.Host,
                    new HookQuery(since, cursor, limit, isForce),
                    cancellationToken).ConfigureAwait(false);

                string etag = HookETags.Of(envelope);
                http.Response.Headers.ETag = etag;
                http.Response.Headers.CacheControl = $"private, max-age={Math.Max(0, envelope.TtlMs / 1000)}";

                if (!isForce)
                {
                    string ifNoneMatch = http.Request.Headers.IfNoneMatch.ToString();
                    if (ifNoneMatch.Contains(etag, StringComparison.OrdinalIgnoreCase))
                    {
                        return Results.StatusCode(StatusCodes.Status304NotModified);
                    }
                }

                return Results.Text(
                    JsonSerializer.Serialize(envelope, HookJson.Options),
                    "application/json; charset=utf-8",
                    Encoding.UTF8);
            }
            catch (HookException exception)
            {
                int statusCode = exception.Code switch
                {
                    HookErrorCodes.Unknown => StatusCodes.Status404NotFound,
                    HookErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
                    HookErrorCodes.BadCursor => StatusCodes.Status400BadRequest,
                    HookErrorCodes.Unavailable => StatusCodes.Status503ServiceUnavailable,
                    _ => StatusCodes.Status400BadRequest,
                };

                return Results.Json(
                    new { error = new { code = exception.Code, message = exception.Message } },
                    HookJson.Options,
                    statusCode: statusCode);
            }
        });

        return endpoints;
    }

    private static HookListItem Describe(HookDescriptor descriptor) => new(
        descriptor.Name,
        descriptor.Owner,
        descriptor.Version,
        descriptor.Mode.ToString().ToLowerInvariant(),
        descriptor.TtlMs,
        descriptor.Auth,
        descriptor.Readers,
        descriptor.DocsPath,
        descriptor.MaxLimit,
        descriptor.InitContext);
}

/// <summary>Ответ <c>GET /api/hooks</c>: дескрипторы без данных.</summary>
/// <param name="Hooks">Объявленные хуки.</param>
public sealed record HookListResponse(IReadOnlyList<HookListItem> Hooks);

/// <summary>Дескриптор хука в списке.</summary>
/// <param name="Hook">Имя хука.</param>
/// <param name="Owner">Владелец — id модуля.</param>
/// <param name="Version">Версия тела.</param>
/// <param name="Mode">Режим: <c>snapshot</c>/<c>append</c>.</param>
/// <param name="TtlMs">Время жизни кэша ответа.</param>
/// <param name="Auth">Требование аутентификации.</param>
/// <param name="Readers">Кто может читать.</param>
/// <param name="DocsPath">Страница банка знаний с описанием тела.</param>
/// <param name="MaxLimit">Максимальный limit чтения.</param>
/// <param name="InitContext">Паспорт хука: схема, Adaptive Card шаблон, настройки опроса.</param>
public sealed record HookListItem(
    string Hook,
    string Owner,
    int Version,
    string Mode,
    int TtlMs,
    string Auth,
    IReadOnlyList<string> Readers,
    string? DocsPath,
    int MaxLimit,
    JsonObject? InitContext = null);
