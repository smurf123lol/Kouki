using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.PluginHost;

/// <summary>
/// Разбирает ограничение поверхностей из <c>module.json</c> и сужает объявленное в коде.
/// </summary>
/// <remarks>
/// Манифест может только сужать: эффективные поверхности — пересечение объявленных
/// атрибутом и перечисленных в манифесте. Расширить объявленное манифестом нельзя.
/// Неизвестное имя поверхности — ошибка загрузки модуля (fail-closed), чтобы опечатка
/// не открывала команду случайно. Пустой список <c>"surfaces": []</c> — валидное
/// ограничение «все поверхности скрыты»: эффективные поверхности становятся
/// <see cref="CommandSurfaces.Internal"/> (доступ только владельцу).
/// </remarks>
public static class ModuleSurfacePolicy
{
    /// <summary>
    /// Разбирает имена поверхностей из манифеста.
    /// </summary>
    /// <param name="names">
    /// Список имён: <c>internal</c>, <c>public</c>, <c>api</c>, <c>mcp</c>; <c>null</c> — ограничения нет;
    /// пустой список — «все поверхности скрыты» (сужение до <see cref="CommandSurfaces.Internal"/>).
    /// </param>
    /// <param name="surfaces">Готовый набор флагов.</param>
    /// <param name="error">Причина ошибки разбора.</param>
    /// <returns><c>true</c>, если разбор успешен или ограничения нет.</returns>
    public static bool TryParse(IEnumerable<string>? names, out CommandSurfaces surfaces, out string? error)
    {
        surfaces = CommandSurfaces.Internal;
        error = null;
        if (names is null)
        {
            return true;
        }

        foreach (string raw in names)
        {
            string name = raw?.Trim().ToLowerInvariant() ?? string.Empty;
            CommandSurfaces flag;
            switch (name)
            {
                case "internal":
                    flag = CommandSurfaces.Internal;
                    break;
                case "public":
                    flag = CommandSurfaces.Public;
                    break;
                case "api":
                    flag = CommandSurfaces.Api;
                    break;
                case "mcp":
                    flag = CommandSurfaces.Mcp;
                    break;
                default:
                    error = $"Неизвестная поверхность '{raw}' в module.json: допустимы internal, public, api, mcp.";
                    return false;
            }

            surfaces |= flag;
        }

        return true;
    }

    /// <summary>
    /// Вычисляет эффективные поверхности: объявленные в коде, суженные манифестом.
    /// </summary>
    /// <param name="declared">Поверхности из <see cref="CommandSurfaceAttribute"/>.</param>
    /// <param name="manifestLimit">Ограничение из манифеста; <c>null</c> — не сужает.</param>
    /// <returns>Эффективный набор флагов.</returns>
    public static CommandSurfaces Effective(CommandSurfaces declared, CommandSurfaces? manifestLimit)
        => manifestLimit is null ? declared : declared & manifestLimit.Value;
}
