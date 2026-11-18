using System.Text.Json.Serialization;

namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Состояние жизненного цикла модуля (T146).
/// </summary>
/// <remarks>
/// Хост ведёт состояние по шагам <see cref="IModuleLifecycle"/>: модуль, который ещё
/// не стартовал, — <see cref="Pending"/>; во время <c>StartAsync</c> — <see cref="Starting"/>;
/// после успешного старта — <see cref="Running"/>. Ошибка или таймаут старта переводят
/// модуль в <see cref="ModuleLifecycleState.Failed"/>; остановка —
/// <see cref="Stopping"/>, после <c>StopAsync</c> — <see cref="Stopped"/>. Модуль без
/// реализации <see cref="IModuleLifecycle"/> считается запущенным сразу после старта
/// (<see cref="Running"/>) и останавливается без вызова кода.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<ModuleLifecycleState>))]
public enum ModuleLifecycleState
{
    /// <summary>Модуль загружен, старт ещё не выполнялся.</summary>
    Pending = 0,

    /// <summary>Выполняется <see cref="IModuleLifecycle.StartAsync"/>.</summary>
    Starting,

    /// <summary>Модуль стартовал (или не имеет собственного жизненного цикла).</summary>
    Running,

    /// <summary>Старт не удался: модуль не публикует эндпоинты/инструменты, команды и хуки отказывают.</summary>
    Failed,

    /// <summary>Выполняется <see cref="IModuleLifecycle.StopAsync"/>.</summary>
    Stopping,

    /// <summary>Модуль остановлен.</summary>
    Stopped,
}

/// <summary>Имена состояний жизненного цикла для health и хуков.</summary>
public static class ModuleLifecycleStates
{
    /// <summary>Строковое имя состояния в нижнем регистре (<c>pending</c>, <c>running</c>, …).</summary>
    /// <param name="state">Состояние.</param>
    /// <returns>Имя для JSON.</returns>
    public static string ToWireName(this ModuleLifecycleState state) => state switch
    {
        ModuleLifecycleState.Pending => "pending",
        ModuleLifecycleState.Starting => "starting",
        ModuleLifecycleState.Running => "running",
        ModuleLifecycleState.Failed => "failed",
        ModuleLifecycleState.Stopping => "stopping",
        ModuleLifecycleState.Stopped => "stopped",
        _ => "pending",
    };
}
