using Kouki.Kagedama.Contracts;
using Kouki.Mugura.DependencyInjection;
using Kouki.Tasks.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Tasks.DependencyInjection;

/// <summary>
/// Регистрация модуля задач в общем контейнере хоста.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет команды задач, приём фразы и генераторы заголовков и тегов.
    /// </summary>
    /// <param name="services">Коллекция сервисов.</param>
    /// <param name="options">Настройки модуля; <c>null</c> — значения по умолчанию.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddTasks(this IServiceCollection services, TaskModuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        options ??= new TaskModuleOptions();

        services.TryAddSingleton(new IntakeOptions
        {
            ConfidenceThreshold = options.ConfidenceThreshold,
            DefaultSource = options.DefaultSource,
            TagMode = options.TagMode,
            TagModeBySource = options.TagModeBySource,
            AsyncModelTagging = true,
        });
        services.TryAddSingleton<TaskIntakeService>();
        services.TryAddSingleton<ITaskIntake>(sp => new TaskIntakeAdapter(sp.GetRequiredService<TaskIntakeService>()));
        services.TryAddSingleton<ITaskFactory>(new TaskFactoryAdapter());
        services.TryAddSingleton<ITaskTitleGenerator>(_ =>
        {
            if (options.IntentLlm is { Enabled: true } llm)
            {
                return new LlmTaskTitleGenerator(new HttpClient(), llm.Endpoint, llm.Model, RuleTaskTitleGenerator.Instance);
            }

            return RuleTaskTitleGenerator.Instance;
        });
        services.TryAddSingleton<ITaskTagGenerator>(_ =>
        {
            if (options.IntentLlm is { Enabled: true } llm)
            {
                return new LlmTaskTagGenerator(new HttpClient(), llm.Endpoint, llm.Model);
            }

            return NullTaskTagGenerator.Instance;
        });

        // Сборка модуля регистрирует свои команды. Если композиция уже зарегистрировала
        // общий реестр команд (TryAddSingleton в AddMugura), этот вызов для реестра
        // остаётся без эффекта — порядок вызовов в хосте задаёт набор команд.
        services.AddMugura(typeof(AddTaskHandler).Assembly);

        return services;
    }
}
