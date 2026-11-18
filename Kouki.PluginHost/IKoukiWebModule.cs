using Microsoft.AspNetCore.Routing;
using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.PluginHost;

/// <summary>
/// Модуль, которому нужны собственные HTTP-эндпоинты.
/// </summary>
/// <remarks>
/// Контракт <see cref="IKoukiModule"/> намеренно не зависит от ASP.NET Core: он живёт
/// в <c>Kouki.Kagedama.Contracts</c>, который должен оставаться «чистым». Поэтому
/// маппинг эндпоинтов — отдельный интерфейс в плагин-хосте: хост проверяет
/// <see cref="IKoukiWebModule"/> у загруженного модуля и вызывает
/// <see cref="MapEndpoints"/> после построения приложения.
/// </remarks>
public interface IKoukiWebModule : IKoukiModule
{
    /// <summary>Регистрирует HTTP-эндпоинты модуля.</summary>
    /// <param name="endpoints">Маршрутизатор хоста.</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
