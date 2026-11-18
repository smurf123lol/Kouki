using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;

namespace Kouki.Tests.PluginHost.Fixtures.ModuleA;

// В Mugura одна команда = один тип DTO: реестр отдаёт хендлер по типу команды,
/// поэтому у каждой команды модуля свой record.

/// <summary>Публичная команда: доступна другим модулям и в HTTP-фасаде.</summary>
public sealed record FixturePublicCommand : ICommand;

/// <summary>Внутренняя команда: без атрибута поверхности — только для своего модуля.</summary>
public sealed record FixtureInternalCommand : ICommand;

/// <summary>Команда, объявленная только для MCP; публикуется лишь вместе с дескриптором.</summary>
public sealed record FixtureMcpCommand : ICommand;

/// <summary>Команда, возвращающая версию приватной зависимости модуля.</summary>
public sealed record FixtureDepVersionCommand : ICommand;

/// <summary>Команда, возвращающая имя контекста ядра.</summary>
public sealed record FixtureContextNameCommand : ICommand;

/// <summary>Публичная команда: доступна другим модулям и в HTTP-фасаде.</summary>
[Command("fixture_public", Category = CommandCategory.FileOperations)]
[CommandSurface(CommandSurfaces.Public | CommandSurfaces.Api)]
public sealed class FixturePublicHandler : ICommandHandler<FixturePublicCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixturePublicCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(new JsonObject
        {
            ["command"] = "fixture_public",
            ["module"] = "fake-a",
        });
}

/// <summary>Внутренняя команда: без атрибута — только для своего модуля.</summary>
[Command("fixture_internal", Category = CommandCategory.FileOperations)]
public sealed class FixtureInternalHandler : ICommandHandler<FixtureInternalCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixtureInternalCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create("fixture_internal"));
}

/// <summary>Команда, объявленная только для MCP; публикуется лишь вместе с дескриптором.</summary>
[Command("fixture_mcp", Category = CommandCategory.FileOperations)]
[CommandSurface(CommandSurfaces.Mcp)]
public sealed class FixtureMcpHandler : ICommandHandler<FixtureMcpCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixtureMcpCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(new JsonObject
        {
            ["command"] = "fixture_mcp",
            ["ok"] = true,
        });
}

/// <summary>Возвращает версию приватной зависимости модуля — должен быть 2.0.0, а не хостовая 1.0.0.</summary>
[Command("fixture_dep_version", Category = CommandCategory.FileOperations)]
public sealed class FixtureDepVersionHandler : ICommandHandler<FixtureDepVersionCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixtureDepVersionCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create(Kouki.Tests.PluginHost.Fixtures.Dep.DepMarker.Version));
}

/// <summary>Возвращает имя контекста ядра: доказывает совпадение типов Shimi у хоста и модуля.</summary>
[Command("fixture_context_name", Category = CommandCategory.FileOperations)]
public sealed class FixtureContextNameHandler : ICommandHandler<FixtureContextNameCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixtureContextNameCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(JsonValue.Create(context?.Name ?? "no-context"));
}

/// <summary>Команда с подтверждением: доступна через API, но требует подтверждения.</summary>
public sealed record FixtureDangerousCommand : ICommand;

/// <summary>Опасная команда модуля: проверяет гейт RequiresConfirmation в /api/command.</summary>
[Command("fixture_dangerous", Category = CommandCategory.Dangerous, RequiresConfirmation = true)]
[CommandSurface(CommandSurfaces.Api)]
public sealed class FixtureDangerousHandler : ICommandHandler<FixtureDangerousCommand>
{
    /// <inheritdoc />
    public Task<JsonNode> HandleAsync(
        FixtureDangerousCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<JsonNode>(new JsonObject
        {
            ["command"] = "fixture_dangerous",
            ["ok"] = true,
        });
}
