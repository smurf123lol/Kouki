using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Kouki.Kagedama.Contracts;
using Microsoft.Data.Sqlite;

namespace Kouki.Kagedama.Data;

/// <summary>
/// Реализация хранилища телеметрии сэмплов wake-word в SQLite (WAL-режим).
/// </summary>
public sealed class SqliteWakeTelemetryStore : IWakeTelemetryStore
{
    private const string SelectColumns =
        "sample_id AS SampleId, batch_id AS BatchId, station_id AS StationId, " +
        "trigger_type AS TriggerType, l1_score AS L1Score, l2_score AS L2Score, " +
        "l1_threshold AS L1Threshold, l2_threshold AS L2Threshold, agc_gain_db AS AgcGainDb, " +
        "snr_est_db AS SnrEstDb, captured_at_unix_ms AS CapturedAtUnixMs, " +
        "received_at_utc AS ReceivedAtUtc, sample_rate AS SampleRate, " +
        "pcm_byte_length AS PcmByteLength, audio_path AS AudioPath, sha256 AS Sha256, " +
        "status AS Status, vad_speech_prob AS VadSpeechProb, vad_processed_at AS VadProcessedAt, " +
        "manual_label AS ManualLabel, labeled_at AS LabeledAt, labeled_by AS LabeledBy";

    private const string TableInitSql = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS wake_batches (
            batch_id        TEXT PRIMARY KEY,
            station_id      TEXT NOT NULL,
            flush_reason    TEXT NOT NULL,
            dropped_count   INTEGER NOT NULL DEFAULT 0,
            sample_count    INTEGER NOT NULL,
            received_at_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS wake_samples (
            sample_id           TEXT PRIMARY KEY,
            batch_id            TEXT NOT NULL,
            station_id          TEXT NOT NULL,
            trigger_type        TEXT NOT NULL,
            l1_score            REAL NOT NULL,
            l2_score            REAL NOT NULL,
            l1_threshold        REAL NOT NULL,
            l2_threshold        REAL NOT NULL,
            agc_gain_db         REAL NULL,
            snr_est_db          REAL NULL,
            captured_at_unix_ms INTEGER NOT NULL,
            received_at_utc     TEXT NOT NULL,
            sample_rate         INTEGER NOT NULL,
            pcm_byte_length     INTEGER NOT NULL,
            audio_path          TEXT NOT NULL,
            sha256              TEXT NOT NULL,
            status              TEXT NOT NULL,
            vad_speech_prob     REAL NULL,
            vad_processed_at    TEXT NULL,
            manual_label        TEXT NULL,
            labeled_at          TEXT NULL,
            labeled_by          TEXT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_wake_samples_status ON wake_samples (status);
        CREATE INDEX IF NOT EXISTS ix_wake_samples_captured ON wake_samples (captured_at_unix_ms DESC);
        CREATE INDEX IF NOT EXISTS ix_wake_samples_station ON wake_samples (station_id);
    """;

    static SqliteWakeTelemetryStore()
    {
        SqlMapper.AddTypeHandler(DateTimeOffsetHandler.Instance);
        SqlMapper.AddTypeHandler(NullableDateTimeOffsetHandler.Instance);
    }

    private sealed class DateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public static DateTimeOffsetHandler Instance { get; } = new();

        public override void SetValue(IDbDataParameter parameter, DateTimeOffset value)
        {
            parameter.Value = value.ToString("O");
        }

        public override DateTimeOffset Parse(object value)
        {
            if (value is DateTimeOffset dto) return dto;
            if (value is DateTime dt) return new DateTimeOffset(dt);
            if (value is string s && DateTimeOffset.TryParse(s, out var parsed)) return parsed;
            return DateTimeOffset.MinValue;
        }
    }

    private sealed class NullableDateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset?>
    {
        public static NullableDateTimeOffsetHandler Instance { get; } = new();

        public override void SetValue(IDbDataParameter parameter, DateTimeOffset? value)
        {
            parameter.Value = value?.ToString("O") ?? (object)DBNull.Value;
        }

        public override DateTimeOffset? Parse(object value)
        {
            if (value == null || value is DBNull) return null;
            if (value is DateTimeOffset dto) return dto;
            if (value is DateTime dt) return new DateTimeOffset(dt);
            if (value is string s && DateTimeOffset.TryParse(s, out var parsed)) return parsed;
            return null;
        }
    }

    private readonly SqliteSession _session;

    public SqliteWakeTelemetryStore(string databasePath)
        : this(new SqliteSession(databasePath))
    {
    }

    public SqliteWakeTelemetryStore(SqliteSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var connection = new SqliteConnection(DatabaseInitializer.BuildConnectionString(_session.DatabasePath));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = TableInitSql;
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public async Task RecordBatchAsync(WakeBatchRecord batch, IReadOnlyList<WakeSampleRecord> samples, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(samples);

        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string insertBatchSql = """
            INSERT INTO wake_batches (batch_id, station_id, flush_reason, dropped_count, sample_count, received_at_utc)
            VALUES (@BatchId, @StationId, @FlushReason, @DroppedCount, @SampleCount, @ReceivedAtUtc)
            ON CONFLICT(batch_id) DO UPDATE SET
                dropped_count = excluded.dropped_count,
                sample_count = excluded.sample_count;
        """;

        await lease.Connection.ExecuteAsync(new CommandDefinition(
            insertBatchSql,
            new
            {
                batch.BatchId,
                batch.StationId,
                batch.FlushReason,
                batch.DroppedCount,
                batch.SampleCount,
                ReceivedAtUtc = batch.ReceivedAtUtc.ToString("O")
            },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        const string insertSampleSql = """
            INSERT INTO wake_samples (
                sample_id, batch_id, station_id, trigger_type, l1_score, l2_score,
                l1_threshold, l2_threshold, agc_gain_db, snr_est_db, captured_at_unix_ms,
                received_at_utc, sample_rate, pcm_byte_length, audio_path, sha256,
                status, vad_speech_prob, vad_processed_at, manual_label, labeled_at, labeled_by
            )
            VALUES (
                @SampleId, @BatchId, @StationId, @TriggerType, @L1Score, @L2Score,
                @L1Threshold, @L2Threshold, @AgcGainDb, @SnrEstDb, @CapturedAtUnixMs,
                @ReceivedAtUtc, @SampleRate, @PcmByteLength, @AudioPath, @Sha256,
                @Status, @VadSpeechProb, @VadProcessedAt, @ManualLabel, @LabeledAt, @LabeledBy
            )
            ON CONFLICT(sample_id) DO NOTHING;
        """;

        foreach (WakeSampleRecord s in samples)
        {
            await lease.Connection.ExecuteAsync(new CommandDefinition(
                insertSampleSql,
                new
                {
                    s.SampleId,
                    s.BatchId,
                    s.StationId,
                    s.TriggerType,
                    s.L1Score,
                    s.L2Score,
                    s.L1Threshold,
                    s.L2Threshold,
                    s.AgcGainDb,
                    s.SnrEstDb,
                    s.CapturedAtUnixMs,
                    ReceivedAtUtc = s.ReceivedAtUtc.ToString("O"),
                    s.SampleRate,
                    s.PcmByteLength,
                    s.AudioPath,
                    s.Sha256,
                    s.Status,
                    s.VadSpeechProb,
                    VadProcessedAt = s.VadProcessedAt?.ToString("O"),
                    s.ManualLabel,
                    LabeledAt = s.LabeledAt?.ToString("O"),
                    s.LabeledBy
                },
                lease.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<WakeSampleRecord?> GetSampleAsync(string sampleId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleId);

        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        string query = $"SELECT {SelectColumns} FROM wake_samples WHERE sample_id = @SampleId LIMIT 1";

        return await lease.Connection.QuerySingleOrDefaultAsync<WakeSampleRecord>(new CommandDefinition(
            query,
            new { SampleId = sampleId },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WakeSampleRecord>> GetReviewQueueAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        int take = Math.Clamp(limit, 1, 200);
        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        string query = $"SELECT {SelectColumns} FROM wake_samples WHERE status = '{WakeTelemetryStatus.ReviewQueue}' ORDER BY captured_at_unix_ms DESC LIMIT @Limit";

        IEnumerable<WakeSampleRecord> rows = await lease.Connection.QueryAsync<WakeSampleRecord>(new CommandDefinition(
            query,
            new { Limit = take },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WakeSampleRecord>> GetPendingVadSamplesAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        int take = Math.Clamp(limit, 1, 200);
        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        string query = $"SELECT {SelectColumns} FROM wake_samples WHERE status = '{WakeTelemetryStatus.Incoming}' ORDER BY captured_at_unix_ms ASC LIMIT @Limit";

        IEnumerable<WakeSampleRecord> rows = await lease.Connection.QueryAsync<WakeSampleRecord>(new CommandDefinition(
            query,
            new { Limit = take },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.ToList();
    }

    /// <inheritdoc />
    public async Task UpdateVadResultAsync(string sampleId, float speechProb, string newStatus, string newAudioPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleId);

        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        const string sql = """
            UPDATE wake_samples
            SET vad_speech_prob = @SpeechProb,
                vad_processed_at = @ProcessedAt,
                status = @NewStatus,
                audio_path = @NewAudioPath
            WHERE sample_id = @SampleId;
        """;

        await lease.Connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                SampleId = sampleId,
                SpeechProb = speechProb,
                ProcessedAt = DateTimeOffset.UtcNow.ToString("O"),
                NewStatus = newStatus,
                NewAudioPath = newAudioPath
            },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClassifySampleAsync(string sampleId, string label, string newStatus, string newAudioPath, string? labeledBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        const string sql = """
            UPDATE wake_samples
            SET manual_label = @Label,
                status = @NewStatus,
                audio_path = @NewAudioPath,
                labeled_at = @LabeledAt,
                labeled_by = @LabeledBy
            WHERE sample_id = @SampleId;
        """;

        await lease.Connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                SampleId = sampleId,
                Label = label,
                NewStatus = newStatus,
                NewAudioPath = newAudioPath,
                LabeledAt = DateTimeOffset.UtcNow.ToString("O"),
                LabeledBy = labeledBy
            },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UndoClassificationAsync(string sampleId, string newAudioPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleId);

        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        const string sql = """
            UPDATE wake_samples
            SET manual_label = NULL,
                status = @Status,
                audio_path = @NewAudioPath,
                labeled_at = NULL,
                labeled_by = NULL
            WHERE sample_id = @SampleId;
        """;

        await lease.Connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                SampleId = sampleId,
                Status = WakeTelemetryStatus.ReviewQueue,
                NewAudioPath = newAudioPath
            },
            lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WakeTelemetryStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await using SqliteLease lease = await _session.OpenAsync(cancellationToken).ConfigureAwait(false);
        const string sql = """
            SELECT
                CAST(COUNT(*) AS INTEGER) AS TotalSamples,
                CAST(COALESCE(SUM(CASE WHEN status = 'INCOMING' THEN 1 ELSE 0 END), 0) AS INTEGER) AS IncomingCount,
                CAST(COALESCE(SUM(CASE WHEN status = 'AUTO_NOISE' THEN 1 ELSE 0 END), 0) AS INTEGER) AS AutoNoiseCount,
                CAST(COALESCE(SUM(CASE WHEN status = 'REVIEW_QUEUE' THEN 1 ELSE 0 END), 0) AS INTEGER) AS ReviewQueueCount,
                CAST(COALESCE(SUM(CASE WHEN status = 'LABELED' THEN 1 ELSE 0 END), 0) AS INTEGER) AS LabeledCount,
                CAST(COALESCE(SUM(CASE WHEN status = 'DISCARDED' THEN 1 ELSE 0 END), 0) AS INTEGER) AS DiscardedCount
            FROM wake_samples;
        """;

        return await lease.Connection.QuerySingleAsync<WakeTelemetryStats>(new CommandDefinition(
            sql,
            transaction: lease.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
