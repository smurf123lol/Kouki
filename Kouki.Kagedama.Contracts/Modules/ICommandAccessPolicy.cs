namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Решает, может ли модуль вызвать команду другого модуля через реестр.
/// </summary>
/// <remarks>
/// Принадлежность команды модулю определяется по сборке хендлера: реестр
/// «сборка → moduleId» собирает плагин-хост. Проверка выполняется в ядре,
/// поэтому политика живёт в контрактах.
/// </remarks>
public interface ICommandAccessPolicy
{
    /// <summary>
    /// Можно ли вызвать команду с данными поверхностями из указанного модуля.
    /// </summary>
    /// <param name="surfaces">Поверхности команды из <see cref="CommandSurfaceAttribute"/>.</param>
    /// <param name="callerModuleId">Идентификатор модуля, который вызывает команду.</param>
    /// <param name="ownerModuleId">Идентификатор модуля-владельца команды.</param>
    /// <returns><c>true</c>, если вызов разрешён.</returns>
    bool IsCallable(CommandSurfaces surfaces, string callerModuleId, string ownerModuleId);
}

/// <summary>
/// Политика доступа по умолчанию: fail-closed.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>владелец всегда вызывает свои команды;</item>
/// <item>чужой модуль — только команды с флагом <see cref="CommandSurfaces.Public"/>;</item>
/// <item><see cref="CommandSurfaces.Api"/> и <see cref="CommandSurfaces.Mcp"/> сами по себе
/// межмодульный вызов не разрешают.</item>
/// </list>
/// </remarks>
public sealed class DefaultCommandAccessPolicy : ICommandAccessPolicy
{
    /// <inheritdoc />
    public bool IsCallable(CommandSurfaces surfaces, string callerModuleId, string ownerModuleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerModuleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerModuleId);

        if (string.Equals(callerModuleId, ownerModuleId, StringComparison.Ordinal))
        {
            return true;
        }

        return (surfaces & CommandSurfaces.Public) == CommandSurfaces.Public
            && surfaces != CommandSurfaces.Internal;
    }
}
