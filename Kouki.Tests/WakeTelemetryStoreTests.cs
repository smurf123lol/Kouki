using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Data;
using Xunit;

namespace Kouki.Tests;

public sealed class WakeTelemetryStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly SqliteWakeTelemetryStore _store;

    public WakeTelemetryStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wake-telem-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "telemetry.db");
        _store = new SqliteWakeTelemetryStore(_dbPath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task RecordBatch_And_GetSample_WorksCorrectly()
    {
        var batch = new WakeBatchRecord(
            BatchId: "batch_1",
            StationId: "station_kitchen",
            FlushReason: "wake_flush",
            DroppedCount: 0,
            SampleCount: 1,
            ReceivedAtUtc: DateTimeOffset.UtcNow
        );

        var sample = new WakeSampleRecord(
            SampleId: "sample_101",
            BatchId: "batch_1",
            StationId: "station_kitchen",
            TriggerType: "L2_TRIGGER",
            L1Score: 0.85f,
            L2Score: 0.94f,
            L1Threshold: 0.45f,
            L2Threshold: 0.75f,
            AgcGainDb: 3.5f,
            SnrEstDb: 15.2f,
            CapturedAtUnixMs: 1700000000000,
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SampleRate: 16000,
            PcmByteLength: 48000,
            AudioPath: "/tmp/sample_101.wav",
            Sha256: "abc123sha",
            Status: WakeTelemetryStatus.ReviewQueue
        );

        await _store.RecordBatchAsync(batch, new[] { sample });

        var fetched = await _store.GetSampleAsync("sample_101");
        Assert.NotNull(fetched);
        Assert.Equal("sample_101", fetched.SampleId);
        Assert.Equal("station_kitchen", fetched.StationId);
        Assert.Equal("L2_TRIGGER", fetched.TriggerType);
        Assert.Equal(0.85f, fetched.L1Score);
        Assert.Equal(0.94f, fetched.L2Score);
        Assert.Equal(WakeTelemetryStatus.ReviewQueue, fetched.Status);
    }

    [Fact]
    public async Task DuplicateSampleId_IsIgnoredIdempotently()
    {
        var batch = new WakeBatchRecord("batch_dup", "st", "idle", 0, 1, DateTimeOffset.UtcNow);
        var sample1 = new WakeSampleRecord("dup_1", "batch_dup", "st", "L1_ONLY", 0.7f, 0.2f, 0.45f, 0.75f, null, null, 1000, DateTimeOffset.UtcNow, 16000, 48000, "/p1", "sha1", WakeTelemetryStatus.Incoming);
        var sample2 = new WakeSampleRecord("dup_1", "batch_dup", "st", "L1_ONLY", 0.9f, 0.5f, 0.45f, 0.75f, null, null, 2000, DateTimeOffset.UtcNow, 16000, 48000, "/p2", "sha2", WakeTelemetryStatus.Incoming);

        await _store.RecordBatchAsync(batch, new[] { sample1 });
        await _store.RecordBatchAsync(batch, new[] { sample2 }); // Повторный ID

        var fetched = await _store.GetSampleAsync("dup_1");
        Assert.NotNull(fetched);
        Assert.Equal(0.7f, fetched.L1Score); // Осталась первая запись
    }

    [Fact]
    public async Task GetReviewQueue_ReturnsOnlyReviewQueueOrderedByCapturedDesc()
    {
        var batch = new WakeBatchRecord("b1", "st", "flush", 0, 3, DateTimeOffset.UtcNow);
        var s1 = new WakeSampleRecord("q1", "b1", "st", "L2_TRIGGER", 0.8f, 0.9f, 0.45f, 0.75f, null, null, 1000, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.ReviewQueue);
        var s2 = new WakeSampleRecord("q2", "b1", "st", "L1_ONLY", 0.8f, 0.1f, 0.45f, 0.75f, null, null, 3000, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.Incoming);
        var s3 = new WakeSampleRecord("q3", "b1", "st", "L2_TRIGGER", 0.8f, 0.95f, 0.45f, 0.75f, null, null, 2000, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.ReviewQueue);

        await _store.RecordBatchAsync(batch, new[] { s1, s2, s3 });

        var queue = await _store.GetReviewQueueAsync(10);
        Assert.Equal(2, queue.Count);
        Assert.Equal("q3", queue[0].SampleId); // timestamp 2000 > 1000
        Assert.Equal("q1", queue[1].SampleId);
    }

    [Fact]
    public async Task UpdateVadResult_And_ClassifySample_And_Undo()
    {
        var batch = new WakeBatchRecord("b2", "st", "flush", 0, 1, DateTimeOffset.UtcNow);
        var sample = new WakeSampleRecord("v1", "b2", "st", "L1_ONLY", 0.75f, 0.2f, 0.45f, 0.75f, null, null, 1000, DateTimeOffset.UtcNow, 16000, 48000, "/orig.wav", "sha", WakeTelemetryStatus.Incoming);

        await _store.RecordBatchAsync(batch, new[] { sample });

        // 1. VAD сортировка
        await _store.UpdateVadResultAsync("v1", 0.82f, WakeTelemetryStatus.ReviewQueue, "/review/v1.wav");
        var afterVad = await _store.GetSampleAsync("v1");
        Assert.NotNull(afterVad);
        Assert.Equal(0.82f, afterVad.VadSpeechProb);
        Assert.Equal(WakeTelemetryStatus.ReviewQueue, afterVad.Status);
        Assert.Equal("/review/v1.wav", afterVad.AudioPath);

        // 2. Ручная классификация
        await _store.ClassifySampleAsync("v1", WakeTelemetryLabel.Confuser, WakeTelemetryStatus.Labeled, "/labeled/confuser/v1.wav", "auditor_1");
        var afterClassify = await _store.GetSampleAsync("v1");
        Assert.NotNull(afterClassify);
        Assert.Equal(WakeTelemetryStatus.Labeled, afterClassify.Status);
        Assert.Equal(WakeTelemetryLabel.Confuser, afterClassify.ManualLabel);
        Assert.Equal("auditor_1", afterClassify.LabeledBy);
        Assert.NotNull(afterClassify.LabeledAt);

        // 3. Отмена
        await _store.UndoClassificationAsync("v1", "/review/v1.wav");
        var afterUndo = await _store.GetSampleAsync("v1");
        Assert.NotNull(afterUndo);
        Assert.Equal(WakeTelemetryStatus.ReviewQueue, afterUndo.Status);
        Assert.Null(afterUndo.ManualLabel);
    }

    [Fact]
    public async Task GetStats_ComputesCountsCorrectly()
    {
        var batch = new WakeBatchRecord("b_stat", "st", "flush", 0, 4, DateTimeOffset.UtcNow);
        var s1 = new WakeSampleRecord("st1", "b_stat", "st", "L1", 0.5f, 0.1f, 0.45f, 0.75f, null, null, 100, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.Incoming);
        var s2 = new WakeSampleRecord("st2", "b_stat", "st", "L1", 0.5f, 0.1f, 0.45f, 0.75f, null, null, 200, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.AutoNoise);
        var s3 = new WakeSampleRecord("st3", "b_stat", "st", "L2", 0.9f, 0.9f, 0.45f, 0.75f, null, null, 300, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.ReviewQueue);
        var s4 = new WakeSampleRecord("st4", "b_stat", "st", "L2", 0.9f, 0.9f, 0.45f, 0.75f, null, null, 400, DateTimeOffset.UtcNow, 16000, 48000, "/p", "s", WakeTelemetryStatus.Labeled);

        await _store.RecordBatchAsync(batch, new[] { s1, s2, s3, s4 });

        var stats = await _store.GetStatsAsync();
        Assert.Equal(4, stats.TotalSamples);
        Assert.Equal(1, stats.IncomingCount);
        Assert.Equal(1, stats.AutoNoiseCount);
        Assert.Equal(1, stats.ReviewQueueCount);
        Assert.Equal(1, stats.LabeledCount);
        Assert.Equal(0, stats.DiscardedCount);
    }
}
