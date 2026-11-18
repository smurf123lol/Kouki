using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Kouki.PluginHost;

/// <summary>
/// Маппинг эндпоинтов веб-модулей с fail-closed по каждому модулю.
/// </summary>
/// <remarks>
/// <see cref="IKoukiWebModule.MapEndpoints"/> — шаг загрузки (T139 §2.3): исключение
/// одного модуля не должно ронять хост. Модуль помечается <c>failed</c> с текстом
/// причины (виден в <c>health.modules</c>), остальные модули маппятся дальше.
/// </remarks>
public static class WebModuleEndpoints
{
    /// <summary>
    /// Маппит эндпоинты всех загруженных веб-модулей; упавший модуль помечается failed.
    /// </summary>
    /// <param name="endpoints">Точка расширения хоста (обычно <c>WebApplication</c>).</param>
    /// <param name="report">Отчёт загрузки модулей.</param>
    /// <param name="logger">Логгер хоста; <c>null</c> — без логирования.</param>
    public static void MapAll(IEndpointRouteBuilder endpoints, ModulesReport report, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(report);

        foreach (IKoukiWebModule webModule in report.LoadedModules
                     .Select(module => module.Module)
                     .OfType<IKoukiWebModule>()
                     .ToArray())
        {
            string moduleId = webModule.Id;
            try
            {
                webModule.MapEndpoints(endpoints);
            }
            catch (Exception exception)
            {
                string error = $"MapEndpoints модуля упал: {exception.GetType()}: {exception.Message}";
                report.MarkFailed(moduleId, error);
                logger?.LogError(
                    exception,
                    "Веб-модуль {ModuleId} упал в MapEndpoints: {Error}",
                    moduleId,
                    error);
            }
        }
    }
}
