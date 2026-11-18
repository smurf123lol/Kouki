using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.DuplicateCommandInModule;

/// <summary>
/// Модуль, объявляющий одно и то же имя команды дважды в своей сборке: нужен тесту
/// дедупликации T144 П2 (фикс D1).
/// </summary>
/// <remarks>
/// Дубль внутри одного модуля проверяет загрузчик (<c>PluginLoader.DetectDuplicateCommands</c>):
/// модуль должен уйти в <c>failed</c> с причиной <c>duplicate_command:dup_in_module</c>,
/// а не уронить хост на построении реестра команд.
/// </remarks>
public sealed class DuplicateInModuleModule : IKoukiModule
{
    /// <inheritdoc />
    public string Id => "duplicate-in-module";

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies { get; } =
        new[] { typeof(DuplicateInModuleModule).Assembly };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }
}

/// <summary>Аргументы первой команды-дубля.</summary>
public sealed record FirstDuplicateCommand(string? Text = null) : ICommand;

/// <summary>Первая команда модуля с именем <c>dup_in_module</c>.</summary>
[Command("dup_in_module", Category = CommandCategory.FileOperations)]
public sealed class FirstDuplicateHandler : ICommandHandler<FirstDuplicateCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FirstDuplicateCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("first"));
}

/// <summary>Аргументы второй команды-дубля.</summary>
public sealed record SecondDuplicateCommand(string? Text = null) : ICommand;

/// <summary>Вторая команда модуля с тем же именем <c>dup_in_module</c>.</summary>
[Command("dup_in_module", Category = CommandCategory.FileOperations)]
public sealed class SecondDuplicateHandler : ICommandHandler<SecondDuplicateCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        SecondDuplicateCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("second"));
}
