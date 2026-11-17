// Kouki.Tests/PingExample.cs
// Пример команды для тестов: раньше жил в Ubusuna и был единственной командой
// платформенного слоя. После T133 Ubusuna растворена, а пример остался в тестах —
// так реестр команд в тестовом хосте собирается из одной сборки.
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using System.Text.Json.Nodes;

namespace Kouki.Tests;

public record PingCommand : ICommand;

[Command("ping", Description = "Проверка связи", Category = CommandCategory.Navigation)]
public class PingHandler : ICommandHandler<PingCommand>
{
    public Task<JsonNode> HandleAsync(PingCommand command, IExecutionContext? context = null, CancellationToken ct = default)
    {
        return Task.FromResult<JsonNode>(JsonValue.Create("pong"));
    }
}
