using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Tests.PluginHost.Fixtures.ModuleA;

/// <summary>Тестовый модуль: команды, поверхности и приватная зависимость версии 2.0.0.</summary>
public sealed class FakeModule : IKoukiModule
{
    /// <inheritdoc />
    public string Id => "fake-a";

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies { get; } =
        new[] { typeof(FakeModule).Assembly };

    /// <inheritdoc />
    public IReadOnlyCollection<ModuleToolDescriptor> McpTools { get; } = new[]
    {
        new ModuleToolDescriptor(
            "fixture_mcp",
            "Тестовый MCP-инструмент модуля A.",
            new System.Text.Json.Nodes.JsonObject
            {
                ["type"] = "object",
                ["properties"] = new System.Text.Json.Nodes.JsonObject(),
            },
            "fixture_mcp"),
    };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton(new ConfiguredService());
    }
}

/// <summary>Сервис, который модуль регистрирует в общем DI: тест проверяет, что ConfigureServices вызван.</summary>
public sealed class ConfiguredService { }
