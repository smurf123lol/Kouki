using Kouki.Mugura.DependencyInjection;
using Kouki.Questions.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Questions.DependencyInjection;

/// <summary>
/// Регистрация модуля вопросов в общем контейнере хоста.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет команду <c>ask</c>.
    /// </summary>
    /// <param name="services">Контейнер хоста.</param>
    /// <remarks>
    /// <c>AddMugura</c> зовётся как страховка: реестр команд в настоящих хостах собирает
    /// композиция, и её вызов выигрывает (TryAddSingleton), а здесь остаётся пустой ход.
    /// </remarks>
    public static IServiceCollection AddQuestions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMugura(typeof(AskHandler).Assembly);

        return services;
    }
}
