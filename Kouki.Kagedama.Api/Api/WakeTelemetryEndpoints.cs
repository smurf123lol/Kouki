using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kouki.Kagedama.Api.Api;

/// <summary>
/// HTTP-эндпоинты телеметрии wake-word, VAD-сортировки и Web UI аудита (T131).
/// </summary>
public static class WakeTelemetryEndpoints
{
    private static readonly FormOptions DefaultFormOptions = new()
    {
        MultipartBodyLengthLimit = 16 * 1024 * 1024 // 16 MB
    };

    public static IEndpointRouteBuilder MapWakeTelemetryApi(
        this IEndpointRouteBuilder endpoints,
        string? baseStoragePath = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        IOptions<KoukiServerOptions>? options = endpoints.ServiceProvider.GetService<IOptions<KoukiServerOptions>>();
        string storagePath = baseStoragePath ?? options?.Value.TelemetryDirectory ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "telemetry_harvested");

        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");

        // П3: Приём батчей
        api.MapPost("/api/v1/telemetry/wake-samples/batch", (
            HttpContext context,
            IWakeTelemetryStore store,
            Channel<string> vadChannel,
            ILoggerFactory loggerFactory,
            CancellationToken ct) => BatchUploadHandler(context, store, vadChannel, storagePath, loggerFactory.CreateLogger("WakeTelemetry.Batch"), ct));

        // П5: Очередь ручного аудита
        api.MapGet("/api/v1/telemetry/review-queue", async (
            int? limit,
            IWakeTelemetryStore store,
            CancellationToken ct) =>
        {
            var samples = await store.GetReviewQueueAsync(limit ?? 50, ct).ConfigureAwait(false);
            return Results.Ok(samples);
        });

        // П5: Стриминг аудиофайла сэмпла
        api.MapGet("/api/v1/telemetry/audio/{id}", async (
            string id,
            IWakeTelemetryStore store,
            CancellationToken ct) =>
        {
            var sample = await store.GetSampleAsync(id, ct).ConfigureAwait(false);
            if (sample == null || !File.Exists(sample.AudioPath))
            {
                return Results.NotFound(new { error = "Сэмпл не найден" });
            }
            return Results.File(sample.AudioPath, "audio/wav", enableRangeProcessing: true);
        });

        // П5: Классификация сэмпла (горячие клавиши 1, 2, 3, 4, Del)
        api.MapPost("/api/v1/telemetry/classify/{id}", async (
            string id,
            JsonElement body,
            IWakeTelemetryStore store,
            CancellationToken ct) =>
        {
            if (!body.TryGetProperty("label", out var labelProp) || string.IsNullOrWhiteSpace(labelProp.GetString()))
            {
                return Results.BadRequest(new { error = "Поле 'label' обязательно (TP, CONFUSER, SPEECH_NEG, NOISE, DISCARD)" });
            }

            string label = labelProp.GetString()!.Trim().ToUpperInvariant();
            var sample = await store.GetSampleAsync(id, ct).ConfigureAwait(false);
            if (sample == null)
            {
                return Results.NotFound(new { error = "Сэмпл не найден" });
            }

            string subDir = label switch
            {
                WakeTelemetryLabel.Tp => "labeled/tp",
                WakeTelemetryLabel.Confuser => "labeled/confuser",
                WakeTelemetryLabel.SpeechNeg => "labeled/speech_neg",
                WakeTelemetryLabel.Noise => "labeled/noise",
                WakeTelemetryLabel.Discard => "discarded",
                _ => string.Empty
            };

            if (string.IsNullOrEmpty(subDir))
            {
                return Results.BadRequest(new { error = $"Неизвестная метка: {label}" });
            }

            string targetDir = Path.Combine(storagePath, subDir);
            Directory.CreateDirectory(targetDir);
            string targetPath = Path.Combine(targetDir, $"{id}.wav");

            if (File.Exists(sample.AudioPath) && !string.Equals(sample.AudioPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(sample.AudioPath, targetPath, overwrite: true);
            }

            string newStatus = (label == WakeTelemetryLabel.Discard)
                ? WakeTelemetryStatus.Discarded
                : WakeTelemetryStatus.Labeled;

            await store.ClassifySampleAsync(id, label, newStatus, targetPath, labeledBy: "auditor", ct).ConfigureAwait(false);

            return Results.Ok(new { status = "ok", sample_id = id, label, new_status = newStatus });
        });

        // П5: Отмена классификации (клавиша Z)
        api.MapPost("/api/v1/telemetry/undo/{id}", async (
            string id,
            IWakeTelemetryStore store,
            CancellationToken ct) =>
        {
            var sample = await store.GetSampleAsync(id, ct).ConfigureAwait(false);
            if (sample == null)
            {
                return Results.NotFound(new { error = "Сэмпл не найден" });
            }

            string targetDir = Path.Combine(storagePath, "review_queue");
            Directory.CreateDirectory(targetDir);
            string targetPath = Path.Combine(targetDir, $"{id}.wav");

            if (File.Exists(sample.AudioPath) && !string.Equals(sample.AudioPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(sample.AudioPath, targetPath, overwrite: true);
            }

            await store.UndoClassificationAsync(id, targetPath, ct).ConfigureAwait(false);

            return Results.Ok(new { status = "ok", sample_id = id });
        });

        // П5: Сводная статистика телеметрии
        api.MapGet("/api/v1/telemetry/stats", async (
            IWakeTelemetryStore store,
            CancellationToken ct) =>
        {
            var stats = await store.GetStatsAsync(ct).ConfigureAwait(false);
            return Results.Ok(stats);
        });

        // П5: Web UI аудита
        endpoints.MapGet("/telemetry/review", () => Results.Content(ReviewDashboardHtml, "text/html; charset=utf-8"));

        return endpoints;
    }

    private static async Task<IResult> BatchUploadHandler(
        HttpContext context,
        IWakeTelemetryStore store,
        Channel<string> vadChannel,
        string storagePath,
        ILogger logger,
        CancellationToken ct)
    {
        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest(new { error = "Ожидается multipart/form-data" });
        }

        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(DefaultFormOptions, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Ошибка чтения multipart формы");
            return Results.BadRequest(new { error = "Некорректный multipart/form-data" });
        }

        string manifestJson = form["manifest"].ToString();
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return Results.BadRequest(new { error = "Отсутствует часть 'manifest'" });
        }

        WakeBatchManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<WakeBatchManifest>(manifestJson);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Ошибка десериализации манифеста батча");
            return Results.BadRequest(new { error = "Невалидный JSON манифеста" });
        }

        if (manifest == null || string.IsNullOrWhiteSpace(manifest.BatchId))
        {
            return Results.BadRequest(new { error = "Манифест пуст или отсутствует batch_id" });
        }

        string incomingDir = Path.Combine(storagePath, "incoming");
        string reviewDir = Path.Combine(storagePath, "review_queue");
        Directory.CreateDirectory(incomingDir);
        Directory.CreateDirectory(reviewDir);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var acceptedIds = new List<string>();
        var rejectedIds = new List<string>();
        var samplesToSave = new List<WakeSampleRecord>();
        var incomingToVad = new List<string>();

        foreach (var item in manifest.Samples)
        {
            if (string.IsNullOrWhiteSpace(item.SampleId) || string.IsNullOrWhiteSpace(item.PartName))
            {
                rejectedIds.Add(item.SampleId ?? "unknown");
                continue;
            }

            IFormFile? audioFile = form.Files[item.PartName];
            if (audioFile == null || audioFile.Length == 0)
            {
                rejectedIds.Add(item.SampleId);
                continue;
            }

            using var mem = new MemoryStream();
            await audioFile.CopyToAsync(mem, ct).ConfigureAwait(false);
            byte[] rawBytes = mem.ToArray();

            // Если станция прислала чистый PCM без заголовка, оборачиваем в WAV
            byte[] wavBytes;
            if (rawBytes.Length >= 4 && rawBytes[0] == 'R' && rawBytes[1] == 'I' && rawBytes[2] == 'F' && rawBytes[3] == 'F')
            {
                wavBytes = rawBytes;
            }
            else
            {
                wavBytes = WavHelper.WrapPcm16(rawBytes, item.SampleRate, (short)item.Channels, (short)item.BitsPerSample);
            }

            string sha256 = Convert.ToHexString(SHA256.HashData(wavBytes)).ToLowerInvariant();

            // L2-активации сразу идут в review_queue, L1_ONLY — в incoming для VAD сортировки
            bool isL2 = string.Equals(item.Trigger, "L2_TRIGGER", StringComparison.OrdinalIgnoreCase);
            string initialStatus = isL2 ? WakeTelemetryStatus.ReviewQueue : WakeTelemetryStatus.Incoming;
            string targetDir = isL2 ? reviewDir : incomingDir;
            string audioPath = Path.Combine(targetDir, $"{item.SampleId}.wav");

            await File.WriteAllBytesAsync(audioPath, wavBytes, ct).ConfigureAwait(false);

            var record = new WakeSampleRecord(
                SampleId: item.SampleId,
                BatchId: manifest.BatchId,
                StationId: string.IsNullOrWhiteSpace(manifest.StationId) ? "station" : manifest.StationId,
                TriggerType: item.Trigger,
                L1Score: item.L1Score,
                L2Score: item.L2Score,
                L1Threshold: item.L1Threshold,
                L2Threshold: item.L2Threshold,
                AgcGainDb: item.AgcGainDb,
                SnrEstDb: item.SnrEstDb,
                CapturedAtUnixMs: item.CapturedAtUnixMs > 0 ? item.CapturedAtUnixMs : now.ToUnixTimeMilliseconds(),
                ReceivedAtUtc: now,
                SampleRate: item.SampleRate,
                PcmByteLength: wavBytes.Length - WavHelper.WavHeaderBytes,
                AudioPath: audioPath,
                Sha256: sha256,
                Status: initialStatus
            );

            samplesToSave.Add(record);
            acceptedIds.Add(item.SampleId);

            if (!isL2)
            {
                incomingToVad.Add(item.SampleId);
            }
        }

        var batchRecord = new WakeBatchRecord(
            BatchId: manifest.BatchId,
            StationId: string.IsNullOrWhiteSpace(manifest.StationId) ? "station" : manifest.StationId,
            FlushReason: string.IsNullOrWhiteSpace(manifest.FlushReason) ? "wake_flush" : manifest.FlushReason,
            DroppedCount: manifest.DroppedSinceLastBatch,
            SampleCount: acceptedIds.Count,
            ReceivedAtUtc: now
        );

        await store.RecordBatchAsync(batchRecord, samplesToSave, ct).ConfigureAwait(false);

        foreach (string sampleId in incomingToVad)
        {
            vadChannel.Writer.TryWrite(sampleId);
        }

        logger.LogInformation("Принят батч телеметрии {BatchId} от {Station}: принято {Accepted}, отклонено {Rejected}",
            manifest.BatchId, manifest.StationId, acceptedIds.Count, rejectedIds.Count);

        return Results.Ok(new
        {
            batch_id = manifest.BatchId,
            accepted_ids = acceptedIds,
            rejected_ids = rejectedIds,
            server_time_unix_ms = now.ToUnixTimeMilliseconds()
        });
    }

    private const string ReviewDashboardHtml = """
        <!DOCTYPE html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>Kouki Wake Telemetry Review</title>
          <style>
            :root {
              --bg: #12151c;
              --card: #1c2230;
              --text: #e6edf3;
              --muted: #8b949e;
              --border: #30363d;
              --green: #2ea043;
              --yellow: #d29922;
              --orange: #db6d28;
              --blue: #58a6ff;
              --red: #f85149;
            }
            body {
              font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Helvetica, Arial, sans-serif;
              background: var(--bg);
              color: var(--text);
              margin: 0;
              padding: 20px;
              display: flex;
              flex-direction: column;
              align-items: center;
            }
            .container {
              width: 100%;
              max-width: 800px;
            }
            header {
              display: flex;
              justify-content: space-between;
              align-items: center;
              border-bottom: 1px solid var(--border);
              padding-bottom: 12px;
              margin-bottom: 20px;
            }
            h1 { font-size: 1.3rem; margin: 0; }
            .stats { font-size: 0.85rem; color: var(--muted); }
            .stats span { margin-left: 10px; font-weight: bold; color: var(--text); }
            .card {
              background: var(--card);
              border: 1px solid var(--border);
              border-radius: 8px;
              padding: 20px;
              box-shadow: 0 4px 12px rgba(0,0,0,0.3);
              margin-bottom: 20px;
            }
            .meta-grid {
              display: grid;
              grid-template-columns: repeat(2, 1fr);
              gap: 10px;
              font-size: 0.9rem;
              margin-bottom: 16px;
            }
            .meta-item { display: flex; justify-content: space-between; border-bottom: 1px dashed var(--border); padding-bottom: 4px; }
            .meta-label { color: var(--muted); }
            .audio-box {
              display: flex;
              align-items: center;
              gap: 15px;
              margin: 15px 0;
            }
            audio { width: 100%; outline: none; }
            .keys-hint {
              background: #0d1117;
              border: 1px solid var(--border);
              border-radius: 6px;
              padding: 12px;
              margin-top: 15px;
            }
            .keys-grid {
              display: grid;
              grid-template-columns: repeat(3, 1fr);
              gap: 8px;
              font-size: 0.85rem;
            }
            .key-item { display: flex; align-items: center; gap: 6px; }
            kbd {
              background: #21262d;
              border: 1px solid var(--border);
              border-radius: 4px;
              padding: 2px 6px;
              font-size: 0.8rem;
              font-family: monospace;
              color: var(--blue);
            }
            .actions-bar {
              display: flex;
              gap: 10px;
              margin-top: 15px;
              flex-wrap: wrap;
            }
            button {
              padding: 8px 14px;
              border: none;
              border-radius: 6px;
              font-weight: 600;
              cursor: pointer;
              transition: opacity 0.15s;
            }
            button:hover { opacity: 0.85; }
            .btn-tp { background: var(--green); color: white; }
            .btn-confuser { background: var(--orange); color: white; }
            .btn-speech { background: var(--yellow); color: black; }
            .btn-noise { background: var(--blue); color: white; }
            .btn-del { background: var(--red); color: white; }
            .btn-undo { background: #30363d; color: var(--text); }
            .empty-state { text-align: center; color: var(--muted); padding: 40px; }
          </style>
        </head>
        <body>
          <div class="container">
            <header>
              <h1>Kouki Wake Telemetry Audit</h1>
              <div class="stats" id="stats">Загрузка статистики...</div>
            </header>

            <div id="content">
              <div class="card" id="card">
                <div class="meta-grid">
                  <div class="meta-item"><span class="meta-label">ID Сэмпла:</span><span id="m-id">-</span></div>
                  <div class="meta-item"><span class="meta-label">Станция:</span><span id="m-station">-</span></div>
                  <div class="meta-item"><span class="meta-label">Триггер:</span><span id="m-trigger">-</span></div>
                  <div class="meta-item"><span class="meta-label">Оценки (L1 / L2):</span><span id="m-scores">-</span></div>
                  <div class="meta-item"><span class="meta-label">Пороги (L1 / L2):</span><span id="m-thresholds">-</span></div>
                  <div class="meta-item"><span class="meta-label">Время детекции:</span><span id="m-time">-</span></div>
                </div>

                <div class="audio-box">
                  <audio id="audio" controls autoplay></audio>
                </div>

                <div class="actions-bar">
                  <button class="btn-tp" onclick="classify('TP')">[1] True Positive</button>
                  <button class="btn-confuser" onclick="classify('CONFUSER')">[2] Confuser</button>
                  <button class="btn-speech" onclick="classify('SPEECH_NEG')">[3] Speech Neg</button>
                  <button class="btn-noise" onclick="classify('NOISE')">[4] Noise</button>
                  <button class="btn-del" onclick="classify('DISCARD')">[Del] Discard</button>
                  <button class="btn-undo" onclick="undo()">[Z] Отмена</button>
                </div>

                <div class="keys-hint">
                  <div class="keys-grid">
                    <div class="key-item"><kbd>Space</kbd> Play / Pause</div>
                    <div class="key-item"><kbd>1</kbd> True Positive («эй гин»)</div>
                    <div class="key-item"><kbd>2</kbd> Confuser («агин», «один»)</div>
                    <div class="key-item"><kbd>3</kbd> Speech Neg (разговор)</div>
                    <div class="key-item"><kbd>4</kbd> Noise (стук, хлопок)</div>
                    <div class="key-item"><kbd>Del</kbd> Отбросить сэмпл</div>
                    <div class="key-item"><kbd>Z</kbd> Отменить предыдущее</div>
                  </div>
                </div>
              </div>
            </div>
          </div>

          <script>
            let queue = [];
            let current = null;
            let lastClassifiedId = null;

            async function loadStats() {
              try {
                const res = await fetch('/api/v1/telemetry/stats');
                if (res.ok) {
                  const s = await res.json();
                  document.getElementById('stats').innerHTML =
                    `Очередь: <span>${s.reviewQueueCount}</span> | Не-речь (auto): <span>${s.autoNoiseCount}</span> | Размечено: <span>${s.labeledCount}</span> | Всего: <span>${s.totalSamples}</span>`;
                }
              } catch (e) { console.error(e); }
            }

            async function fetchQueue() {
              try {
                const res = await fetch('/api/v1/telemetry/review-queue?limit=50');
                if (res.ok) {
                  queue = await res.json();
                  nextSample();
                }
              } catch (e) { console.error(e); }
            }

            function nextSample() {
              if (queue.length === 0) {
                document.getElementById('content').innerHTML = '<div class="empty-state"><h3>Очередь аудита пуста!</h3><p>Все сэмплы проверены или ещё не поступили со станции.</p></div>';
                current = null;
                return;
              }
              current = queue.shift();
              document.getElementById('m-id').innerText = current.sampleId;
              document.getElementById('m-station').innerText = current.stationId;
              document.getElementById('m-trigger').innerText = current.triggerType;
              document.getElementById('m-scores').innerText = `${current.l1Score.toFixed(2)} / ${current.l2Score.toFixed(2)}`;
              document.getElementById('m-thresholds').innerText = `${current.l1Threshold.toFixed(2)} / ${current.l2Threshold.toFixed(2)}`;
              document.getElementById('m-time').innerText = new Date(current.capturedAtUnixMs).toLocaleTimeString();

              const audio = document.getElementById('audio');
              audio.src = `/api/v1/telemetry/audio/${current.sampleId}`;
              audio.play().catch(() => {});
            }

            async function classify(label) {
              if (!current) return;
              const sampleId = current.sampleId;
              lastClassifiedId = sampleId;
              try {
                await fetch(`/api/v1/telemetry/classify/${sampleId}`, {
                  method: 'POST',
                  headers: { 'Content-Type': 'application/json' },
                  body: JSON.stringify({ label })
                });
                loadStats();
                nextSample();
              } catch (e) { console.error(e); }
            }

            async function undo() {
              if (!lastClassifiedId) return;
              try {
                await fetch(`/api/v1/telemetry/undo/${lastClassifiedId}`, { method: 'POST' });
                lastClassifiedId = null;
                loadStats();
                fetchQueue();
              } catch (e) { console.error(e); }
            }

            window.addEventListener('keydown', (e) => {
              if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA') return;
              if (e.code === 'Space') {
                e.preventDefault();
                const audio = document.getElementById('audio');
                if (audio.paused) audio.play(); else audio.pause();
              } else if (e.key === '1') {
                classify('TP');
              } else if (e.key === '2') {
                classify('CONFUSER');
              } else if (e.key === '3') {
                classify('SPEECH_NEG');
              } else if (e.key === '4') {
                classify('NOISE');
              } else if (e.key === 'Delete' || e.key === 'Backspace') {
                classify('DISCARD');
              } else if (e.key === 'z' || e.key === 'Z' || e.key === 'я' || e.key === 'Я') {
                undo();
              }
            });

            loadStats();
            fetchQueue();
          </script>
        </body>
        </html>
    """;
}
