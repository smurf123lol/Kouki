using Kouki.Kagedama.Contracts;
using Kouki.Mugura.DependencyInjection;
using Kouki.Questions.Commands;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Kouki.Questions.DependencyInjection;

/// <summary>
/// Регистрация модуля вопросов в общем контейнере хоста.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет команду <c>ask</c>, голосовой приём и хранилище аудио.
    /// </summary>
    /// <param name="services">Контейнер хоста.</param>
    /// <param name="options">Настройки модуля; по умолчанию — как <c>KoukiServerOptions</c>.</param>
    /// <remarks>
    /// <c>AddMugura</c> зовётся как страховка: реестр команд в настоящих хостах собирает
    /// композиция, и её вызов выигрывает (TryAddSingleton), а здесь остаётся пустой ход.
    /// </remarks>
    public static IServiceCollection AddQuestions(this IServiceCollection services, QuestionsModuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        options ??= new QuestionsModuleOptions();

        services.TryAddSingleton<IAudioStore>(sp => new FileAudioStore(
            options.AudioDirectory,
            sp.GetRequiredService<IClassificationJournal>(),
            sp.GetRequiredService<ILogger<FileAudioStore>>()));

        services.TryAddSingleton(sp => new VoiceIntakeService(
            sp.GetRequiredService<ISpeechTranscriber>(),
            sp.GetRequiredService<ITaskIntake>(),
            sp.GetRequiredService<ILogger<VoiceIntakeService>>(),
            options.StoreAudio ? sp.GetRequiredService<IAudioStore>() : null));

        services.AddMugura(typeof(AskHandler).Assembly);

        return services;
    }
}
