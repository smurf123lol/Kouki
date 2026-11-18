using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Kouki.Kagedama.Api.Services;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Api;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Transport;
using Kouki.Mugura.Registry;
using Kouki.PluginHost;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Yasabi;
using Microsoft.Extensions.Options;
using MuguraRouter = Kouki.Mugura.Dispatcher.IRouter;

namespace Kouki.Kagedama.Api.Api;

/// <summary>
/// HTTP-эндпоинты ядра: health, generic-команда, окружение, медиа и прошивка.
/// Доменные эндпоинты (задачи, напоминания, вопросы, журнал, дашборд) отдают модули
/// через <c>IKoukiWebModule.MapEndpoints</c>.
/// </summary>
public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapKoukiApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // health отдаёт и состояние плагинов: без этого «модуль не загрузился»
        // видно только в логах, а мониторинг видит зелёный сервис.
        endpoints.MapGet("/api/health", (IServiceProvider services) =>
        {
            ModulesReport? modules = services.GetService<ModulesReport>();

            return Results.Ok(new
            {
                status = "ok",
                service = "Kagedama.api",
                utc = DateTimeOffset.UtcNow,
                modules = modules is null
                    ? Array.Empty<object>()
                    : modules.Modules.Select(module => (object)new
                    {
                        id = module.Id,
                        version = module.Version?.ToString(),
                        status = module.Status.ToString().ToLowerInvariant(),
                        lifecycle = module.Lifecycle.ToWireName(),
                        error = module.Error,
                    }).ToArray(),
            });
        });

        // Всё, что ниже, ограничено по частоте: health оставлен без лимита, чтобы мониторинг
        // не упирался в 429, когда кто-то другой выедает квоту.
        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");

        api.MapPost("/api/transcribe", transcribeHandler);
    api.MapPost("/api/speech", speechHandler).RequireRateLimiting("api");
        api.MapGet("/api/classifiers", (IClassifierCatalog catalog) => Results.Ok(new { classifiers = catalog.Names }));
        api.MapGet("/api/context", contextHandler);
        api.MapGet("/api/firmware", firmwareInfoHandler);
        api.MapGet("/api/firmware/image", firmwareImageHandler);
        api.MapPost("/api/command", commandHandler);

        endpoints.MapWakeTelemetryApi();
        endpoints.MapHookEndpoints();

        return endpoints;
    }

    private sealed record ReadWavResult(IResult? Error, string? ErrorMessage, int? StatusCode, byte[] Bytes, WavAudio? Audio);

    /// <summary>
    /// Исполняет команду с поверхностью <see cref="CommandSurfaces.Api"/> через один
    /// generic-маршрут (T139 §2.6). Гейт fail-closed: команда без флага <c>Api</c> в
    /// <c>[CommandSurface]</c> (или скрытая ограничением <c>surfaces</c> из module.json)
    /// этим маршрутом не исполняется, даже если её хендлер найден в реестре.
    /// Опасные команды проходят через <c>ICommandConfirmation</c> роутера.
    /// </summary>
    /// <param name="request">Имя команды и аргументы.</param>
    /// <param name="registry">Реестр команд: по нему определяется владелец и поверхность.</param>
    /// <param name="router">Маршрутизатор команд: исполняет команду как обычно.</param>
    /// <param name="httpContext">Текущий запрос: в его контейнере живёт отчёт модулей.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task<IResult> commandHandler(
        CommandRequest request,
        CommandRegistry registry,
        MuguraRouter router,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            return Results.BadRequest(new { error = "Поле command обязательно." });
        }

        CommandEntry? entry = registry.GetEntry(request.Command.Trim());
        if (entry is null)
        {
            return Results.NotFound(new { error = $"Неизвестная команда '{request.Command}'." });
        }

        ModulesReport? modules = httpContext.RequestServices.GetService<ModulesReport>();
        CommandSurfaces declared = CommandSurfaceCatalog.GetSurfaces(entry.HandlerType);
        CommandSurfaces effective = ModuleSurfacePolicy.Effective(
            declared, modules?.ManifestSurfacesOf(entry.HandlerType.Assembly));

        if ((effective & CommandSurfaces.Api) == 0)
        {
            return Results.NotFound(new
            {
                error = $"Команда '{entry.Name}' недоступна через API: её поверхность не включает Api.",
            });
        }

        JsonNode? result = await router
            .RouteAsync(entry.Name, request.Args, context: null, cancellationToken)
            .ConfigureAwait(false);

        return Results.Json(result);
    }

    /// <summary>
    /// Что за окружение исполняет команды: имя контекста и объявленные сервисы.
    /// Нужно и человеку, и агенту — чтобы понимать, чего в этом окружении нет.
    /// </summary>
    private static IResult contextHandler(IContextRegistry registry)
    {
        IExecutionContext? context = registry.GetDefaultContext();

        if (context is null)
        {
            return Results.Ok(new { name = (string?)null, services = Array.Empty<string>() });
        }

        return Results.Ok(new
        {
            name = context.Name,
            services = context.DescribeServices(),
            fileSystem = context.FileSystem.GetType().Name,
            terminal = context.Terminal.GetType().Name,
            stateStore = context.StateStore.GetType().Name,
            hasServiceProvider = context.Services is not null,
        });
    }

    /// <summary>
    /// Только распознавание: WAV на входе, текст на выходе. Без маршрутизации и задач —
    /// чтобы проверять качество ASR отдельно от понимания фразы.
    /// </summary>
    /// <summary>
    /// Озвучивает текст: станция и бот забирают WAV 16 кГц моно и играют его.
    /// </summary>
    /// <param name="request">Текст для синтеза.</param>
    /// <param name="synthesizer">Голос (заглушка, если сборка без sherpa).</param>
    /// <param name="loggerFactory">Фабрика логгеров.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task<IResult> speechHandler(
        SpeechRequest? request,
        ISpeechSynthesizer synthesizer,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Text))
        {
            return Results.BadRequest(new { error = "Поле 'text' обязательно." });
        }

        if (request.Voice is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Voice))
            {
                return Results.BadRequest(new { error = "Поле 'voice' пустое: нечего выбирать." });
            }

            if (!Kouki.Un.SpeechVoiceResolver.TryValidateVoiceName(request.Voice, out string? voiceError))
            {
                return Results.BadRequest(new { error = voiceError });
            }
        }

        if (!synthesizer.IsConfigured)
        {
            return Results.Json(
                new { error = synthesizer.UnavailableReason ?? "Озвучивание не подключено." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            SpeechSynthesisResult result = await synthesizer
                .SynthesizeAsync(request.Text, request.Voice, cancellationToken)
                .ConfigureAwait(false);

            return Results.File(result.Wav, "audio/wav", "speech.wav");
        }
        catch (ArgumentException ex)
        {
            loggerFactory.CreateLogger("Kouki.Kagedama.Api").LogWarning("Ошибка выбора голоса для синтеза: {Error}", ex.Message);
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Results.Json(
                new { error = $"Не удалось озвучить: {ex.Message}" },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> transcribeHandler(
        HttpRequest request,
        ISpeechTranscriber transcriber,
        IModuleHostSettings settings,
        CancellationToken cancellationToken)
    {

        if (transcriber is Kouki.Un.UnavailableSpeechTranscriber)
        {
            return Results.Json(
                new { error = Kouki.Un.UnavailableSpeechTranscriber.Reason },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        ReadWavResult wav = await ReadWavAsync(request, settings, cancellationToken);

        if (wav.Error is not null)
        {
            return wav.Error;
        }

        byte[] bytes = wav.Bytes;
        WavAudio audio = wav.Audio!;

        TranscriptionResult transcription = await transcriber.TranscribeAsync(
            new MemoryStream(bytes, writable: false),
            new AudioFormat(audio.SampleRate, audio.Channels, AudioEncoding.Wav),
            cancellationToken);

        if (string.IsNullOrWhiteSpace(transcription.Text))
        {
            return Results.Json(
                new { error = "Речь не распознана.", durationSec = audio.Duration.TotalSeconds },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        return Results.Ok(new
        {
            transcript = transcription.Text,
            confidence = transcription.Confidence,
            durationSec = audio.Duration.TotalSeconds,
        });
    }

    private static IResult firmwareInfoHandler(
        string? current,
        KoukiServerOptions options)
    {
        // мимо команды Mugura: опрос метаданных бинарных образов прошивок станции (OTA), нет состояния домена
        var (status, info) = FirmwareService.GetLatestFirmware(current, options);
        return status switch
        {
            FirmwareCheckStatus.NotConfigured => Results.NotFound(new { error = "firmware-not-configured" }),
            FirmwareCheckStatus.NotFound => Results.NotFound(new { error = "firmware-not-found" }),
            FirmwareCheckStatus.Success when info is not null => Results.Ok(info),
            _ => Results.NotFound(new { error = "firmware-not-found" }),
        };
    }

    private static IResult firmwareImageHandler(
        string? version,
        HttpContext httpContext,
        KoukiServerOptions options)
    {
        // мимо команды Mugura: потоковая отдача бинарного файла прошивки из файловой системы напрямую клиенту, нет логики домена
        var (status, stream, sha256, _) = FirmwareService.TryOpenFile(version, options);
        if (status == FirmwareCheckStatus.NotConfigured)
        {
            return Results.NotFound(new { error = "firmware-not-configured" });
        }

        if (status == FirmwareCheckStatus.NotFound || stream is null)
        {
            return Results.NotFound(new { error = "firmware-not-found" });
        }

        httpContext.Response.Headers.ETag = $"\"{sha256}\"";
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.File(stream, "application/octet-stream", enableRangeProcessing: false);
    }

    /// <summary>
    /// Читает WAV из тела запроса с теми же ограничениями, что и голосовой приём.
    /// Ошибка возвращается готовым результатом, чтобы вызывающий не дублировал проверки.
    /// </summary>
    private static async Task<ReadWavResult> ReadWavAsync(
        HttpRequest request,
        IModuleHostSettings settings,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength is long declared && declared > settings.MaxVoiceBytes)
        {
            string msg = $"Запись больше {settings.MaxVoiceBytes} байт.";
            return new ReadWavResult(Results.Json(
                new { error = msg },
                statusCode: StatusCodes.Status413PayloadTooLarge), msg, StatusCodes.Status413PayloadTooLarge, [], null);
        }

        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;

        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > settings.MaxVoiceBytes)
            {
                string msg = $"Запись больше {settings.MaxVoiceBytes} байт.";
                return new ReadWavResult(Results.Json(
                    new { error = msg },
                    statusCode: StatusCodes.Status413PayloadTooLarge), msg, StatusCodes.Status413PayloadTooLarge, [], null);
            }

            buffer.Write(chunk, 0, read);
        }

        byte[] bytes = buffer.ToArray();

        if (bytes.Length == 0)
        {
            string msg = "Пустое тело запроса: ожидался WAV.";
            return new ReadWavResult(Results.BadRequest(new { error = msg }), msg, StatusCodes.Status400BadRequest, [], null);
        }

        if (!WavReader.TryParse(bytes, out WavAudio? audio, out string? wavError) || audio is null)
        {
            string msg = wavError ?? "Ошибка формата WAV.";
            return new ReadWavResult(Results.Json(
                new { error = msg },
                statusCode: StatusCodes.Status415UnsupportedMediaType), msg, StatusCodes.Status415UnsupportedMediaType, bytes, null);
        }

        if (audio.Duration > TimeSpan.FromSeconds(settings.MaxVoiceSeconds))
        {
            string msg = $"Запись длиннее {settings.MaxVoiceSeconds} с.";
            return new ReadWavResult(Results.Json(
                new { error = msg },
                statusCode: StatusCodes.Status413PayloadTooLarge), msg, StatusCodes.Status413PayloadTooLarge, bytes, audio);
        }

        return new ReadWavResult(null, null, null, bytes, audio);
    }
}
