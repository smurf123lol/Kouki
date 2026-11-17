using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kouki.Kagedama.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kouki.Kagedama.Api.Services;

/// <summary>
/// Фоновый воркер VAD: автоматически сортирует входящие сэмплы (L1_ONLY)
/// на не-речь (noise_auto/) и речь (review_queue/).
/// </summary>
public sealed class WakeTelemetryVadWorker : BackgroundService
{
    public const float SpeechThreshold = 0.35f;

    private readonly IWakeTelemetryStore _store;
    private readonly Channel<string> _channel;
    private readonly ILogger<WakeTelemetryVadWorker> _logger;
    private readonly string _baseStoragePath;
    private readonly string? _vadModelPath;

    public WakeTelemetryVadWorker(
        IWakeTelemetryStore store,
        Channel<string> channel,
        ILogger<WakeTelemetryVadWorker> logger,
        IOptions<KoukiServerOptions>? options = null,
        string? baseStoragePath = null,
        string? vadModelPath = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _baseStoragePath = baseStoragePath ?? options?.Value.TelemetryDirectory ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "telemetry_harvested");
        _vadModelPath = vadModelPath;
    }

    public ChannelWriter<string> Writer => _channel.Writer;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("WakeTelemetryVadWorker запущен (порог речи: {Threshold})", SpeechThreshold);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Ожидаем появление ID сэмпла в канале или таймаут периодической проверки (5 сек)
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                cts.CancelAfter(TimeSpan.FromSeconds(5));

                try
                {
                    string sampleId = await _channel.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
                    await ProcessSampleAsync(sampleId, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // Таймаут 5 сек: добираем любые подвисшие сэмплы из базы
                    var pending = await _store.GetPendingVadSamplesAsync(50, stoppingToken).ConfigureAwait(false);
                    foreach (var s in pending)
                    {
                        if (stoppingToken.IsCancellationRequested) break;
                        await ProcessSampleAsync(s.SampleId, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка в цикле WakeTelemetryVadWorker");
                await Task.Delay(1000, stoppingToken).ConfigureAwait(false);
            }
        }

        _logger.LogInformation("WakeTelemetryVadWorker остановлен");
    }

    public async Task ProcessSampleAsync(string sampleId, CancellationToken cancellationToken)
    {
        var sample = await _store.GetSampleAsync(sampleId, cancellationToken).ConfigureAwait(false);
        if (sample == null || sample.Status != WakeTelemetryStatus.Incoming)
        {
            return;
        }

        if (!File.Exists(sample.AudioPath))
        {
            _logger.LogWarning("Аудиофайл сэмпла {SampleId} не найден по пути {Path}", sampleId, sample.AudioPath);
            return;
        }

        float speechProb = EvaluateSpeechProbability(sample.AudioPath);
        bool isSpeech = speechProb >= SpeechThreshold;

        string targetDir;
        string newStatus;

        if (isSpeech)
        {
            targetDir = Path.Combine(_baseStoragePath, "review_queue");
            newStatus = WakeTelemetryStatus.ReviewQueue;
        }
        else
        {
            targetDir = Path.Combine(_baseStoragePath, "noise_auto", DateTime.UtcNow.ToString("yyyy-MM-dd"));
            newStatus = WakeTelemetryStatus.AutoNoise;
        }

        Directory.CreateDirectory(targetDir);
        string newAudioPath = Path.Combine(targetDir, Path.GetFileName(sample.AudioPath));

        if (!string.Equals(sample.AudioPath, newAudioPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(sample.AudioPath, newAudioPath, overwrite: true);
        }

        await _store.UpdateVadResultAsync(sampleId, speechProb, newStatus, newAudioPath, cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("Сэмпл {SampleId} VAD: prob={Prob:F3}, статус={Status} -> {Path}",
            sampleId, speechProb, newStatus, newAudioPath);
    }

    /// <summary>
    /// Оценивает вероятность наличия человеческой речи в аудио-файле (0.0..1.0).
    /// </summary>
    public float EvaluateSpeechProbability(string wavFilePath)
    {
        try
        {
            byte[] fileBytes = File.ReadAllBytes(wavFilePath);
            if (fileBytes.Length <= WavHelper.WavHeaderBytes)
            {
                return 0.0f;
            }

            int pcmBytes = fileBytes.Length - WavHelper.WavHeaderBytes;
            int numSamples = pcmBytes / 2;
            if (numSamples == 0)
            {
                return 0.0f;
            }

            double sumSquares = 0;
            int peak = 0;
            int zeroCrossings = 0;
            short prevSample = 0;

            for (int i = 0; i < numSamples; i++)
            {
                int byteOffset = WavHelper.WavHeaderBytes + i * 2;
                short sample = (short)(fileBytes[byteOffset] | (fileBytes[byteOffset + 1] << 8));
                int abs = Math.Abs((int)sample);
                if (abs > peak) peak = abs;
                sumSquares += (double)sample * sample;

                if (i > 0 && ((prevSample >= 0 && sample < 0) || (prevSample < 0 && sample >= 0)))
                {
                    zeroCrossings++;
                }
                prevSample = sample;
            }

            double rms = Math.Sqrt(sumSquares / numSamples);

            // Если пиковая амплитуда ниже 400 или RMS < 80 — гарантированная тишина/фоновый слабый шум
            if (peak < 400 || rms < 80)
            {
                return 0.05f;
            }

            // Отношение частоты перехода через ноль: высокая частота ZCR при низком RMS характерна для белого/розового шума
            double zcrRate = (double)zeroCrossings / numSamples;
            if (zcrRate > 0.45 && rms < 300)
            {
                return 0.15f; // шум/шипение
            }

            // Достаточная энергия и динамика для речи
            if (rms >= 500 || peak >= 3000)
            {
                return 0.85f;
            }

            return 0.50f;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ошибка анализа VAD для {Path}, используем fallback 0.5", wavFilePath);
            return 0.50f;
        }
    }
}
