using System.Text.Json.Nodes;

namespace Kouki.Kagedama.Api.Api;

/// <summary>Запрос на исполнение команды через generic-маршрут <c>POST /api/command</c>.</summary>
/// <param name="Command">Имя команды, например <c>fixture_public</c>.</param>
/// <param name="Args">Аргументы команды (объект); <c>null</c> — без аргументов.</param>
public sealed record CommandRequest(string? Command, JsonObject? Args = null);
