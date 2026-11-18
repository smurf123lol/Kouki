using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Kouki.Tests.PluginHost.Fixtures.WebModule;

/// <summary>
/// Веб-модуль: реализует <see cref="IKoukiWebModule"/> из PluginHost. Если сборка
/// PluginHost не shared, хост увидит чужой интерфейс и MapEndpoints не вызовет.
/// </summary>
public sealed class FakeWebModule : IKoukiWebModule
{
    /// <summary>Идентификатор модуля.</summary>
    public const string IdValue = "fake-web";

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
        endpoints.DataSources.Add(new FixtureEndpointDataSource());
    }

    /// <summary>Источник эндпоинтов-маркер: тест по нему видит, что MapEndpoints вызван.</summary>
    private sealed class FixtureEndpointDataSource : EndpointDataSource
    {
        /// <inheritdoc />
        public override IReadOnlyList<Endpoint> Endpoints { get; } = new Endpoint[]
        {
            new RouteEndpoint(
                context =>
                {
                    context.Response.ContentType = "text/plain";
                    return context.Response.WriteAsync("fake-web");
                },
                RoutePatternFactory.Parse("/fixture/web"),
                order: 0,
                new EndpointMetadataCollection(),
                "fixture-web"),
        };

        /// <inheritdoc />
        public override IChangeToken GetChangeToken() => new CancellationChangeToken(CancellationToken.None);
    }
}
