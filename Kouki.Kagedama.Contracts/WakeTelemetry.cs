using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Статусы обработки сэмплов телеметрии wake-word.
/// </summary>
public static class WakeTelemetryStatus
{
    public const string Incoming = "INCOMING";
    public const string AutoNoise = "AUTO_NOISE";
    public const string ReviewQueue = "REVIEW_QUEUE";
    public const string Labeled = "LABELED";
    public const string Discarded = "DISCARDED";
}

/// <summary>
/// Ручные метки классификации аудио-сэмплов.
/// </summary>
public static class WakeTelemetryLabel
{
    public const string Tp = "TP";                  // Истинный wake-word («эй гин»)
    public const string Confuser = "CONFUSER";      // Близкий фонетический конфузер («агин», «эй дин», «один»)
    public const string SpeechNeg = "SPEECH_NEG";   // Бытовая / разговорная речь («деньги», «где» и др.)
    public const string Noise = "NOISE";            // Шум / хлопок / стук / кашель
    public const string Discard = "DISCARD";        // Артефакт / удалить
}

/// <summary>
/// Метаданные сэмпла в JSON-манифесте от станции.
/// </summary>
public sealed class WakeSampleManifestItem
{
    [JsonPropertyName("sample_id")]
    public string SampleId { get; set; } = string.Empty;

    [JsonPropertyName("part_name")]
    public string PartName { get; set; } = string.Empty;

    [JsonPropertyName("trigger")]
    public string Trigger { get; set; } = string.Empty;

    [JsonPropertyName("l1_score")]
    public float L1Score { get; set; }

    [JsonPropertyName("l2_score")]
    public float L2Score { get; set; }

    [JsonPropertyName("l1_threshold")]
    public float L1Threshold { get; set; }

    [JsonPropertyName("l2_threshold")]
    public float L2Threshold { get; set; }

    [JsonPropertyName("agc_gain_db")]
    public float? AgcGainDb { get; set; }

    [JsonPropertyName("snr_est_db")]
    public float? SnrEstDb { get; set; }

    [JsonPropertyName("captured_at_unix_ms")]
    public long CapturedAtUnixMs { get; set; }

    [JsonPropertyName("sample_rate")]
    public int SampleRate { get; set; } = 16000;

    [JsonPropertyName("bits_per_sample")]
    public int BitsPerSample { get; set; } = 16;

    [JsonPropertyName("channels")]
    public int Channels { get; set; } = 1;

    [JsonPropertyName("pcm_byte_length")]
    public int PcmByteLength { get; set; } = 48000;

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

/// <summary>
/// JSON-манифест батча от станции.
/// </summary>
public sealed class WakeBatchManifest
{
    [JsonPropertyName("batch_id")]
    public string BatchId { get; set; } = string.Empty;

    [JsonPropertyName("station_id")]
    public string StationId { get; set; } = string.Empty;

    [JsonPropertyName("flush_reason")]
    public string FlushReason { get; set; } = string.Empty;

    [JsonPropertyName("dropped_since_last_batch")]
    public long DroppedSinceLastBatch { get; set; }

    [JsonPropertyName("samples")]
    public List<WakeSampleManifestItem> Samples { get; set; } = new();
}

/// <summary>
/// Запись о батче в базе данных.
/// </summary>
public sealed class WakeBatchRecord
{
    public string BatchId { get; set; } = string.Empty;
    public string StationId { get; set; } = string.Empty;
    public string FlushReason { get; set; } = string.Empty;
    public long DroppedCount { get; set; }
    public int SampleCount { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }

    public WakeBatchRecord() {}

    public WakeBatchRecord(
        string BatchId,
        string StationId,
        string FlushReason,
        long DroppedCount,
        int SampleCount,
        DateTimeOffset ReceivedAtUtc)
    {
        this.BatchId = BatchId;
        this.StationId = StationId;
        this.FlushReason = FlushReason;
        this.DroppedCount = DroppedCount;
        this.SampleCount = SampleCount;
        this.ReceivedAtUtc = ReceivedAtUtc;
    }
}

/// <summary>
/// Запись о сэмпле телеметрии в базе данных.
/// </summary>
public sealed class WakeSampleRecord
{
    public string SampleId { get; set; } = string.Empty;
    public string BatchId { get; set; } = string.Empty;
    public string StationId { get; set; } = string.Empty;
    public string TriggerType { get; set; } = string.Empty;
    public float L1Score { get; set; }
    public float L2Score { get; set; }
    public float L1Threshold { get; set; }
    public float L2Threshold { get; set; }
    public float? AgcGainDb { get; set; }
    public float? SnrEstDb { get; set; }
    public long CapturedAtUnixMs { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
    public int SampleRate { get; set; }
    public int PcmByteLength { get; set; }
    public string AudioPath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public float? VadSpeechProb { get; set; }
    public DateTimeOffset? VadProcessedAt { get; set; }
    public string? ManualLabel { get; set; }
    public DateTimeOffset? LabeledAt { get; set; }
    public string? LabeledBy { get; set; }

    public WakeSampleRecord() {}

    public WakeSampleRecord(
        string SampleId,
        string BatchId,
        string StationId,
        string TriggerType,
        float L1Score,
        float L2Score,
        float L1Threshold,
        float L2Threshold,
        float? AgcGainDb,
        float? SnrEstDb,
        long CapturedAtUnixMs,
        DateTimeOffset ReceivedAtUtc,
        int SampleRate,
        int PcmByteLength,
        string AudioPath,
        string Sha256,
        string Status,
        float? VadSpeechProb = null,
        DateTimeOffset? VadProcessedAt = null,
        string? ManualLabel = null,
        DateTimeOffset? LabeledAt = null,
        string? LabeledBy = null)
    {
        this.SampleId = SampleId;
        this.BatchId = BatchId;
        this.StationId = StationId;
        this.TriggerType = TriggerType;
        this.L1Score = L1Score;
        this.L2Score = L2Score;
        this.L1Threshold = L1Threshold;
        this.L2Threshold = L2Threshold;
        this.AgcGainDb = AgcGainDb;
        this.SnrEstDb = SnrEstDb;
        this.CapturedAtUnixMs = CapturedAtUnixMs;
        this.ReceivedAtUtc = ReceivedAtUtc;
        this.SampleRate = SampleRate;
        this.PcmByteLength = PcmByteLength;
        this.AudioPath = AudioPath;
        this.Sha256 = Sha256;
        this.Status = Status;
        this.VadSpeechProb = VadSpeechProb;
        this.VadProcessedAt = VadProcessedAt;
        this.ManualLabel = ManualLabel;
        this.LabeledAt = LabeledAt;
        this.LabeledBy = LabeledBy;
    }
}

/// <summary>
/// Сводная статистика телеметрии.
/// </summary>
public sealed class WakeTelemetryStats
{
    public int TotalSamples { get; set; }
    public int IncomingCount { get; set; }
    public int AutoNoiseCount { get; set; }
    public int ReviewQueueCount { get; set; }
    public int LabeledCount { get; set; }
    public int DiscardedCount { get; set; }

    public WakeTelemetryStats() {}

    public WakeTelemetryStats(
        int TotalSamples,
        int IncomingCount,
        int AutoNoiseCount,
        int ReviewQueueCount,
        int LabeledCount,
        int DiscardedCount)
    {
        this.TotalSamples = TotalSamples;
        this.IncomingCount = IncomingCount;
        this.AutoNoiseCount = AutoNoiseCount;
        this.ReviewQueueCount = ReviewQueueCount;
        this.LabeledCount = LabeledCount;
        this.DiscardedCount = DiscardedCount;
    }
}

/// <summary>
/// Интерфейс хранилища телеметрии wake-word.
/// </summary>
public interface IWakeTelemetryStore
{
    Task RecordBatchAsync(WakeBatchRecord batch, IReadOnlyList<WakeSampleRecord> samples, CancellationToken cancellationToken = default);
    Task<WakeSampleRecord?> GetSampleAsync(string sampleId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WakeSampleRecord>> GetReviewQueueAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WakeSampleRecord>> GetPendingVadSamplesAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task UpdateVadResultAsync(string sampleId, float speechProb, string newStatus, string newAudioPath, CancellationToken cancellationToken = default);
    Task ClassifySampleAsync(string sampleId, string label, string newStatus, string newAudioPath, string? labeledBy = null, CancellationToken cancellationToken = default);
    Task UndoClassificationAsync(string sampleId, string newAudioPath, CancellationToken cancellationToken = default);
    Task<WakeTelemetryStats> GetStatsAsync(CancellationToken cancellationToken = default);
}
