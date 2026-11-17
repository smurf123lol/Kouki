namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Режим обращения с тегами во фразе.
/// </summary>
public static class TagModes
{
    /// <summary>
    /// Теги вырезаются из фразы и сохраняются отдельно (по умолчанию).
    /// </summary>
    public const string Extract = "extract";

    /// <summary>
    /// Теги остаются во фразе как часть формулировки, отдельно не сохраняются.
    /// </summary>
    public const string Keep = "keep";

    /// <summary>
    /// Проверяет, что режим известен.
    /// </summary>
    /// <param name="mode">Строка режима.</param>
    public static bool IsKnown(string? mode) =>
        string.Equals(mode, Extract, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mode, Keep, StringComparison.OrdinalIgnoreCase);
}
