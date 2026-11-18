using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.ThrowingWebModule;

/// <summary>
/// Сломанный веб-модуль: бросает из <see cref="MapEndpoints"/>. Хост обязан пережить
/// это (fail-closed на модуль), а не упасть целиком.
/// </summary>
public sealed class ThrowingWebModule : IKoukiWebModule
{
    /// <summary>Идентификатор модуля.</summary>
    public const string IdValue = "throwing-web";

    /// <inheritdoc />
    public string Id => IdValue;

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<Assembly> CommandAssemblies { get; } = Array.Empty<Assembly>();

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        throw new InvalidOperationException("boom в MapEndpoints модуля 'throwing-web'.");
    }
}
