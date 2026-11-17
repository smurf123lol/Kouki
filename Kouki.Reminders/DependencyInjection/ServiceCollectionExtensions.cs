using Kouki.Mugura.DependencyInjection;
using Kouki.Reminders.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Reminders.DependencyInjection;

/// <summary>
/// Регистрация модуля напоминаний в общем контейнере хоста.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет команды напоминаний.
    /// </summary>
    /// <param name="services">Контейнер хоста.</param>
    /// <param name="options">Настройки модуля; <c>null</c> — значения по умолчанию.</param>
    /// <remarks>
    /// <c>AddMugura</c> зовётся как страховка: реестр команд в настоящих хостах собирает
    /// композиция, и её вызов выигрывает (TryAddSingleton), а здесь остаётся пустой ход.
    /// </remarks>
    public static IServiceCollection AddReminders(
        this IServiceCollection services,
        ReminderModuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        options ??= new ReminderModuleOptions();

        services.TryAddSingleton(_ => ReminderTimeZones.Resolve(options.TimeZone));
        services.AddMugura(typeof(AddReminderHandler).Assembly);

        return services;
    }
}
