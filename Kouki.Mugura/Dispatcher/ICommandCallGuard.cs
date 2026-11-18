using Kouki.Mugura.Registry;

namespace Kouki.Mugura.Dispatcher;

/// <summary>
/// Гейт межмодульных вызовов команд: решает, может ли вызывающий исполнить команду.
/// </summary>
/// <remarks>
/// <para>
/// Абстракция живёт в <c>Kouki.Mugura</c>, потому что проверка выполняется на границе
/// роутера, а сам Mugura не знает ни про контракты Kouki, ни про политику доступа.
/// Хост регистрирует реализацию (например, поверх <c>ICommandAccessPolicy</c> из
/// <c>Kouki.Kagedama.Contracts.Modules</c>), а роутер спрашивает её до валидации и
/// диспатча. Без зарегистрированного гейта поведение прежнее: вызов исполняется.
/// </para>
/// <para>
/// Гейт — fail-closed для чужих модулей: если реализация не в состоянии определить
/// владельца команды, вызов блокируется.
/// </para>
/// </remarks>
public interface ICommandCallGuard
{
    /// <summary>
    /// Можно ли вызывающему исполнить команду.
    /// </summary>
    /// <param name="entry">Запись команды из реестра.</param>
    /// <param name="callerModuleId">Кто вызывает: <c>host</c> или id модуля.</param>
    /// <param name="ownerModuleId">Кому принадлежит хендлер: <c>host</c> или id модуля.</param>
    /// <param name="reason">Причина запрета для ответа вызывающему.</param>
    /// <returns><c>true</c>, если вызов разрешён.</returns>
    bool IsAllowed(CommandEntry entry, string callerModuleId, string ownerModuleId, out string? reason);
}

/// <summary>
/// Определяет, какому модулю принадлежит хендлер команды.
/// </summary>
/// <remarks>
/// Реализация у хоста: карта «сборка → id модуля» из отчёта загрузки. Роутер
/// спрашивает владельца, чтобы подставить его в гейт и в scope вложенных вызовов
/// (<see cref="CommandCallScope"/>). Без реализатора владелец считается хостом.
/// </remarks>
public interface ICommandCallOwnerResolver
{
    /// <summary>
    /// id модуля-владельца хендлера или <see cref="CommandCallScope.DefaultCaller"/> для кода хоста.
    /// </summary>
    /// <param name="handlerType">Тип класса-хендлера.</param>
    /// <returns>Идентификатор владельца.</returns>
    string OwnerOf(Type handlerType);
}
