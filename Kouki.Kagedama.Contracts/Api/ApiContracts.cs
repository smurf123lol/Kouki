using System.Text.Json.Nodes;

namespace Kouki.Kagedama.Contracts.Api;

/// <summary>Сводка телеметрии запросов к API.</summary>
public sealed record TelemetryResponse(
    int WindowHours,
    string Since,
    TelemetryTotalsResponse Totals,
    IReadOnlyList<TelemetryEndpointResponse> ByEndpoint,
    IReadOnlyList<TelemetrySourceResponse> BySource);

/// <summary>Итоговые показатели телеметрии.</summary>
public sealed record TelemetryTotalsResponse(
    int Requests,
    int Errors,
    double AvgDurationMs,
    long AudioBytes);

/// <summary>Показатели телеметрии по эндпоинту.</summary>
public sealed record TelemetryEndpointResponse(
    string Endpoint,
    int Requests,
    int Errors,
    double AvgDurationMs,
    long AudioBytes);

/// <summary>Показатели телеметрии по источнику.</summary>
public sealed record TelemetrySourceResponse(
    string Source,
    int Requests,
    int Errors);

/// <summary>Информация об актуальной прошивке станции (OTA).</summary>
public sealed record FirmwareInfoResponse(
    string version,
    string sha256,
    long size,
    string url,
    bool update = true);

/// <summary>Запрос на исполнение команды через generic-маршрут <c>POST /api/command</c>.</summary>
/// <param name="Command">Имя команды, например <c>fixture_public</c>.</param>
/// <param name="Args">Аргументы команды (объект); <c>null</c> — без аргументов.</param>
public sealed record CommandRequest(string? Command, JsonObject? Args = null);
