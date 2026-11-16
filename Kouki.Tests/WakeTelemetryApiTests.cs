using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Xunit;

namespace Kouki.Tests;

public sealed class WakeTelemetryApiTests : IClassFixture<ApiHostFixture>
{
    private readonly ApiHostFixture _fixture;

    public WakeTelemetryApiTests(ApiHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TelemetryEndpoints_FullLifecycle_Upload_Queue_Audio_Classify_Undo()
    {
        HttpClient client = _fixture.Client;

        // 1. Проверяем получение HTML дашборда
        using var htmlResp = await client.GetAsync("/telemetry/review");
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        string html = await htmlResp.Content.ReadAsStringAsync();
        Assert.Contains("Kouki Wake Telemetry Review", html);

        // 2. Отправка некорректного запроса (без multipart) -> 400
        using var badResp = await client.PostAsync("/api/v1/telemetry/wake-samples/batch", new StringContent("bad"));
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

        // 3. Формируем валидный multipart/form-data батч:
        //    Сэмпл 1: L2_TRIGGER (должен сразу пойти в REVIEW_QUEUE)
        //    Сэмпл 2: L1_ONLY (должен пойти в INCOMING)
        using var form = new MultipartFormDataContent();

        string manifestJson = """
        {
          "batch_id": "batch_test_100",
          "station_id": "station_room",
          "flush_reason": "wake_flush",
          "dropped_since_last_batch": 0,
          "samples": [
            {
              "sample_id": "s_l2_01",
              "part_name": "audio_0",
              "trigger": "L2_TRIGGER",
              "l1_score": 0.89,
              "l2_score": 0.94,
              "l1_threshold": 0.45,
              "l2_threshold": 0.75,
              "captured_at_unix_ms": 1700000001000,
              "sample_rate": 16000,
              "bits_per_sample": 16,
              "channels": 1,
              "pcm_byte_length": 48000
            },
            {
              "sample_id": "s_l1_02",
              "part_name": "audio_1",
              "trigger": "L1_ONLY",
              "l1_score": 0.81,
              "l2_score": 0.12,
              "l1_threshold": 0.45,
              "l2_threshold": 0.75,
              "captured_at_unix_ms": 1700000002000,
              "sample_rate": 16000,
              "bits_per_sample": 16,
              "channels": 1,
              "pcm_byte_length": 48000
            }
          ]
        }
        """;

        form.Add(new StringContent(manifestJson, Encoding.UTF8, "application/json"), "manifest");

        // Генерируем 48 000 байт PCM (1.5 с тишины со слабым сигналом)
        byte[] pcm0 = new byte[48000];
        byte[] pcm1 = new byte[48000];
        for (int i = 0; i < pcm0.Length; i += 2)
        {
            pcm0[i] = 10; // L2 PCM
            pcm1[i] = 20; // L1 PCM
        }

        var partAudio0 = new ByteArrayContent(pcm0);
        partAudio0.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(partAudio0, "audio_0", "audio_0.pcm");

        var partAudio1 = new ByteArrayContent(pcm1);
        partAudio1.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(partAudio1, "audio_1", "audio_1.pcm");

        using var uploadResp = await client.PostAsync("/api/v1/telemetry/wake-samples/batch", form);
        Assert.Equal(HttpStatusCode.OK, uploadResp.StatusCode);

        var uploadJson = await uploadResp.Content.ReadFromJsonAsync<JsonNode>();
        Assert.NotNull(uploadJson);
        Assert.Equal("batch_test_100", uploadJson["batch_id"]?.GetValue<string>());
        var accepted = uploadJson["accepted_ids"]?.AsArray();
        Assert.NotNull(accepted);
        Assert.Equal(2, accepted.Count);

        // 4. Проверяем Review Queue: s_l2_01 должен быть там!
        using var queueResp = await client.GetAsync("/api/v1/telemetry/review-queue?limit=50");
        Assert.Equal(HttpStatusCode.OK, queueResp.StatusCode);
        var queueItems = await queueResp.Content.ReadFromJsonAsync<JsonArray>();
        Assert.NotNull(queueItems);
        Assert.Contains(queueItems, item => item?["sampleId"]?.GetValue<string>() == "s_l2_01");

        // 5. Проверяем стриминг аудиофайла
        using var audioResp = await client.GetAsync("/api/v1/telemetry/audio/s_l2_01");
        Assert.Equal(HttpStatusCode.OK, audioResp.StatusCode);
        Assert.Equal("audio/wav", audioResp.Content.Headers.ContentType?.MediaType);
        byte[] wavBytes = await audioResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(48000 + WavHelper.WavHeaderBytes, wavBytes.Length);

        // 6. Проверяем классификацию сэмпла (горячая клавиша 1: TP)
        using var classifyResp = await client.PostAsJsonAsync("/api/v1/telemetry/classify/s_l2_01", new
        {
            label = "TP"
        });
        Assert.Equal(HttpStatusCode.OK, classifyResp.StatusCode);

        // После классификации сэмпл s_l2_01 должен исчезнуть из review-queue
        using var queueRespAfter = await client.GetAsync("/api/v1/telemetry/review-queue?limit=50");
        var queueAfter = await queueRespAfter.Content.ReadFromJsonAsync<JsonArray>();
        Assert.NotNull(queueAfter);
        Assert.DoesNotContain(queueAfter, item => item?["sampleId"]?.GetValue<string>() == "s_l2_01");

        // 7. Проверяем Undo (отмену): s_l2_01 возвращается в review-queue
        using var undoResp = await client.PostAsync("/api/v1/telemetry/undo/s_l2_01", null);
        Assert.Equal(HttpStatusCode.OK, undoResp.StatusCode);

        using var queueRespUndo = await client.GetAsync("/api/v1/telemetry/review-queue?limit=50");
        var queueUndo = await queueRespUndo.Content.ReadFromJsonAsync<JsonArray>();
        Assert.NotNull(queueUndo);
        Assert.Contains(queueUndo, item => item?["sampleId"]?.GetValue<string>() == "s_l2_01");

        // 8. Проверяем статистику
        using var statsResp = await client.GetAsync("/api/v1/telemetry/stats");
        Assert.Equal(HttpStatusCode.OK, statsResp.StatusCode);
        var statsJson = await statsResp.Content.ReadFromJsonAsync<JsonNode>();
        Assert.NotNull(statsJson);
        Assert.True(statsJson["totalSamples"]?.GetValue<int>() >= 2);
    }
}
