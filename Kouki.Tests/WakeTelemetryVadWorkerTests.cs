using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kouki.Tests;

public sealed class WakeTelemetryVadWorkerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _storagePath;
    private readonly SqliteWakeTelemetryStore _store;
    private readonly Channel<string> _channel;
    private readonly WakeTelemetryVadWorker _worker;

    public WakeTelemetryVadWorkerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wake-vad-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "telemetry.db");
        _storagePath = Path.Combine(_tempDir, "telemetry_storage");
        Directory.CreateDirectory(_storagePath);

        _store = new SqliteWakeTelemetryStore(_dbPath);
        _channel = Channel.CreateUnbounded<string>();
        _worker = new WakeTelemetryVadWorker(
            _store,
            _channel,
            NullLogger<WakeTelemetryVadWorker>.Instance,
            baseStoragePath: _storagePath
        );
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
    public async Task ProcessSample_SortsSilenceIntoAutoNoise()
    {
        // 1. Создаем WAV с тишиной (амплитуда 10)
        byte[] pcmSilence = new byte[48000];
        for (int i = 0; i < pcmSilence.Length; i += 2)
        {
            pcmSilence[i] = 10;
        }
        byte[] wavSilence = WavHelper.WrapPcm16(pcmSilence);

        string incomingDir = Path.Combine(_storagePath, "incoming");
        Directory.CreateDirectory(incomingDir);
        string audioPath = Path.Combine(incomingDir, "silence_01.wav");
        await File.WriteAllBytesAsync(audioPath, wavSilence);

        var batch = new WakeBatchRecord("b_vad1", "st", "flush", 0, 1, DateTimeOffset.UtcNow);
        var sample = new WakeSampleRecord(
            SampleId: "silence_01",
            BatchId: "b_vad1",
            StationId: "st",
            TriggerType: "L1_ONLY",
            L1Score: 0.7f,
            L2Score: 0.1f,
            L1Threshold: 0.45f,
            L2Threshold: 0.75f,
            AgcGainDb: null,
            SnrEstDb: null,
            CapturedAtUnixMs: 1000,
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SampleRate: 16000,
            PcmByteLength: 48000,
            AudioPath: audioPath,
            Sha256: "sha_silence",
            Status: WakeTelemetryStatus.Incoming
        );

        await _store.RecordBatchAsync(batch, new[] { sample });

        // 2. Обрабатываем воркером
        await _worker.ProcessSampleAsync("silence_01", CancellationToken.None);

        // 3. Проверяем результат
        var updated = await _store.GetSampleAsync("silence_01");
        Assert.NotNull(updated);
        Assert.Equal(WakeTelemetryStatus.AutoNoise, updated.Status);
        Assert.True(updated.VadSpeechProb < 0.35f);
        Assert.Contains("noise_auto", updated.AudioPath);
        Assert.True(File.Exists(updated.AudioPath));
    }

    [Fact]
    public async Task ProcessSample_SortsLoudSpeechIntoReviewQueue()
    {
        // 1. Создаем WAV с громким гармоническим сигналом (амплитуда 5000, 400 Гц)
        byte[] pcmSpeech = new byte[48000];
        for (int i = 0; i < 24000; i++)
        {
            short s = (short)(Math.Sin(2 * Math.PI * 400 * i / 16000.0) * 5000);
            pcmSpeech[i * 2] = (byte)(s & 0xFF);
            pcmSpeech[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        byte[] wavSpeech = WavHelper.WrapPcm16(pcmSpeech);

        string incomingDir = Path.Combine(_storagePath, "incoming");
        Directory.CreateDirectory(incomingDir);
        string audioPath = Path.Combine(incomingDir, "speech_01.wav");
        await File.WriteAllBytesAsync(audioPath, wavSpeech);

        var batch = new WakeBatchRecord("b_vad2", "st", "flush", 0, 1, DateTimeOffset.UtcNow);
        var sample = new WakeSampleRecord(
            SampleId: "speech_01",
            BatchId: "b_vad2",
            StationId: "st",
            TriggerType: "L1_ONLY",
            L1Score: 0.82f,
            L2Score: 0.2f,
            L1Threshold: 0.45f,
            L2Threshold: 0.75f,
            AgcGainDb: null,
            SnrEstDb: null,
            CapturedAtUnixMs: 2000,
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SampleRate: 16000,
            PcmByteLength: 48000,
            AudioPath: audioPath,
            Sha256: "sha_speech",
            Status: WakeTelemetryStatus.Incoming
        );

        await _store.RecordBatchAsync(batch, new[] { sample });

        // 2. Обрабатываем воркером
        await _worker.ProcessSampleAsync("speech_01", CancellationToken.None);

        // 3. Проверяем результат
        var updated = await _store.GetSampleAsync("speech_01");
        Assert.NotNull(updated);
        Assert.Equal(WakeTelemetryStatus.ReviewQueue, updated.Status);
        Assert.True(updated.VadSpeechProb >= 0.35f);
        Assert.Contains("review_queue", updated.AudioPath);
        Assert.True(File.Exists(updated.AudioPath));
    }
}
