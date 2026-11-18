using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.DuplicateCommandModule;

/// <summary>
/// Модуль, объявляющий уже занятое имя команды: нужен тесту дедупликации T144 П2.
/// </summary>
/// <remarks>
/// Имя <c>fixture_b</c> уже объявляет <c>ModuleB</c>; загрузчик должен перевести один
/// из модулей в <c>failed</c> с причиной <c>duplicate_command:fixture_b</c>, а не уронить
/// хост на построении реестра команд.
/// </remarks>
public sealed class DuplicateCommandModule : IKoukiModule
{
    /// <inheritdoc />
    public string Id => "duplicate-cmd";

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies { get; } =
        new[] { typeof(DuplicateCommandModule).Assembly };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }
}

/// <summary>Аргументы команды-дубля.</summary>
public sealed record DuplicateCommand(string? Text = null) : ICommand;

/// <summary>Команда с именем, совпадающим с командой другого модуля.</summary>
[Command("fixture_b", Category = CommandCategory.FileOperations)]
public sealed class DuplicateCommandHandler : ICommandHandler<DuplicateCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        DuplicateCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("duplicate"));
}
