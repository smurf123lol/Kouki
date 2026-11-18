using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Hosting;

namespace Kouki.Kagedama.Mcp;

/// <summary>
/// Реализация <see cref="IModuleHostSettings"/> для MCP-хоста: транспорт stdio,
/// источник по умолчанию — <c>mcp</c>, журнала запросов и аудио нет.
/// </summary>
/// <param name="host">Настройки композиции.</param>
/// <param name="confidenceThreshold">Порог уверенности распознавания.</param>
internal sealed class McpModuleHostSettings(KoukiHostSettings host, double confidenceThreshold)
    : IModuleHostSettings
{
    /// <inheritdoc />
    public string HostKind => "mcp";

    /// <inheritdoc />
    public string DefaultSource => TaskSources.Mcp;

    /// <inheritdoc />
    public double ConfidenceThreshold => confidenceThreshold;

    /// <inheritdoc />
    public int MaxTextLength => 2000;

    /// <inheritdoc />
    public string TagMode => host.TagMode;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> TagModeBySource => host.TagModeBySource;

    /// <inheritdoc />
    public bool RequestLogEnabled => false;

    /// <inheritdoc />
    public int RequestLogMaxRows => 0;

    /// <inheritdoc />
    public long AudioMaxBytes => 0;

    public int AudioRetentionDays => 0;

    public int AudioLabeledRetentionDays => 0;

    public long MaxVoiceBytes => 5 * 1024 * 1024;

    public int MaxVoiceSeconds => 30;

    public string? AudioDirectory => null;

    /// <inheritdoc />
    public bool StoreAudio => false;
}
