namespace Kouki.Kagedama.Api.Api;

/// <summary>Информация об актуальной прошивке станции (OTA).</summary>
public sealed record FirmwareInfoResponse(
    string version,
    string sha256,
    long size,
    string url,
    bool update = true);
