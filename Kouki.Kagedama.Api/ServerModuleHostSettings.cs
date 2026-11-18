using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Hosting;

namespace Kouki.Kagedama.Api;

/// <summary>
/// Реализация <see cref="IModuleHostSettings"/> для API-хоста: значения из
/// <see cref="KoukiServerOptions"/> и общей композиции.
/// </summary>
/// <param name="options">Настройки HTTP-хоста.</param>
/// <param name="host">Настройки композиции.</param>
internal sealed class ServerModuleHostSettings(KoukiServerOptions options, KoukiHostSettings host)
    : IModuleHostSettings
{
    /// <inheritdoc />
    public string HostKind => "api";

    /// <inheritdoc />
    public string DefaultSource => host.DefaultSource;

    /// <inheritdoc />
    public double ConfidenceThreshold => host.ConfidenceThreshold;

    /// <inheritdoc />
    public int MaxTextLength => options.MaxTextLength;

    /// <inheritdoc />
    public string TagMode => host.TagMode;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> TagModeBySource => host.TagModeBySource;

    /// <inheritdoc />
    public bool RequestLogEnabled => options.RequestLogEnabled;

    /// <inheritdoc />
    public int RequestLogMaxRows => options.RequestLogMaxRows;

    /// <inheritdoc />
    public string? AudioDirectory => options.AudioDirectory;

    /// <inheritdoc />
    public bool StoreAudio => options.StoreAudio;

    /// <inheritdoc />
    public long AudioMaxBytes => options.AudioMaxBytes;

    public int AudioRetentionDays => options.AudioRetentionDays;

    public int AudioLabeledRetentionDays => options.AudioLabeledRetentionDays;

    public long MaxVoiceBytes => options.MaxVoiceBytes;

    /// <inheritdoc />
    public int MaxVoiceSeconds => options.MaxVoiceSeconds;
}
