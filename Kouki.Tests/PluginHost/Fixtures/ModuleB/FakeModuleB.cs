using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.ModuleB;

/// <summary>Второй тестовый модуль: доказывает, что грузятся несколько модулей и их команды не мешают друг другу.</summary>
public sealed class FakeModuleB : IKoukiModule
{
    /// <inheritdoc />
    public string Id => "fake-b";

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies { get; } =
        new[] { typeof(FakeModuleB).Assembly };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }
}

/// <summary>Аргументы команды модуля B.</summary>
public sealed record ModuleBCommand : ICommand;

/// <summary>Внутренняя команда модуля B.</summary>
[Command("fixture_b", Category = CommandCategory.FileOperations)]
public sealed class FixtureBHandler : ICommandHandler<ModuleBCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        ModuleBCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("fixture_b"));
}
