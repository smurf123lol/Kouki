using System.Text.RegularExpressions;

namespace Kouki.Obsidian;

/// <summary>
/// Работа с YAML-frontmatter заметки: модуль трогает его минимально — только метку
/// <c>kouki_id</c> при создании заметки.
/// </summary>
/// <remarks>
/// Vault не переписывается целиком: существующий frontmatter сохраняется, метка
/// добавляется одной строкой перед закрывающим <c>---</c>. Если frontmatter нет,
/// он создаётся в начале файла.
/// </remarks>
public static class ObsidianFrontmatter
{
    /// <summary>Ключ метки, связывающей файл с записью в базе модуля.</summary>
    public const string KoukiIdKey = "kouki_id";

    private const string Delimiter = "---";

    private static readonly Regex KoukiIdLine = new(
        @"^\s*kouki_id\s*:\s*(?<value>\S+)\s*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex KoukiIdKeyLine = new(
        @"^\s*kouki_id\s*:",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Добавляет <c>kouki_id</c> во frontmatter, если метки ещё нет.
    /// </summary>
    /// <param name="content">Исходный текст заметки.</param>
    /// <param name="koukiId">Идентификатор заметки в базе модуля.</param>
    /// <returns>Текст с меткой; остальное содержимое не меняется.</returns>
    public static string AddKoukiId(string content, Guid koukiId)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (koukiId == Guid.Empty)
        {
            throw new ArgumentException("Идентификатор заметки не может быть пустым.", nameof(koukiId));
        }

        if (HasKoukiIdKey(content))
        {
            return content;
        }

        string newline = DetectNewline(content);
        string idLine = $"{KoukiIdKey}: {koukiId:D}";

        if (TryFindFrontmatter(content, out int openingLineEnd, out int closingLineStart, out string delimiterNewline))
        {
            // Вставляем строку прямо перед закрывающим ---, сохраняя его перевод строки.
            return content.Substring(0, closingLineStart)
                + idLine
                + delimiterNewline
                + content.Substring(closingLineStart);
        }

        return $"{Delimiter}{newline}{idLine}{newline}{Delimiter}{newline}{newline}{content}";
    }

    /// <summary>
    /// Читает <c>kouki_id</c> из frontmatter.
    /// </summary>
    /// <param name="content">Текст заметки.</param>
    /// <param name="koukiId">Найденный идентификатор.</param>
    /// <returns><c>true</c>, если метка найдена и является корректным GUID.</returns>
    public static bool TryReadKoukiId(string content, out Guid koukiId)
    {
        koukiId = Guid.Empty;
        if (string.IsNullOrEmpty(content))
        {
            return false;
        }

        if (!TryFindFrontmatter(content, out int openingLineEnd, out int closingLineStart, out _))
        {
            return false;
        }

        string frontmatter = content.Substring(openingLineEnd, closingLineStart - openingLineEnd);
        Match match = KoukiIdLine.Match(frontmatter);
        if (!match.Success)
        {
            return false;
        }

        return Guid.TryParse(match.Groups["value"].Value.Trim().Trim('"', '\''), out koukiId);
    }

    /// <summary>Проверяет, есть ли во frontmatter заметки ключ <c>kouki_id</c>.</summary>
    public static bool HasKoukiId(string content) => HasKoukiIdKey(content);

    /// <summary>
    /// Проверяет, что документ начинается с YAML-frontmatter, и находит границы блока.
    /// </summary>
    private static bool HasKoukiIdKey(string content)
    {
        if (!TryFindFrontmatter(content, out int openingLineEnd, out int closingLineStart, out _))
        {
            return false;
        }

        string frontmatter = content.Substring(openingLineEnd, closingLineStart - openingLineEnd);
        return KoukiIdKeyLine.IsMatch(frontmatter);
    }

    /// <summary>
    /// Проверяет, что документ начинается с YAML-frontmatter, и находит границы блока.
    /// </summary>
    private static bool TryFindFrontmatter(
        string content,
        out int openingLineEnd,
        out int closingLineStart,
        out string delimiterNewline)
    {
        openingLineEnd = -1;
        closingLineStart = -1;
        delimiterNewline = "\n";

        if (!content.StartsWith(Delimiter, StringComparison.Ordinal))
        {
            return false;
        }

        // Первая строка должна быть ровно --- (возможно, с \r).
        int firstLineEnd = content.IndexOf('\n');
        if (firstLineEnd < 0)
        {
            return false;
        }

        string firstLine = content.Substring(0, firstLineEnd).TrimEnd('\r');
        if (!string.Equals(firstLine, Delimiter, StringComparison.Ordinal))
        {
            return false;
        }

        openingLineEnd = firstLineEnd + 1;
        delimiterNewline = firstLineEnd > 0 && content[firstLineEnd - 1] == '\r' ? "\r\n" : "\n";

        int lineStart = openingLineEnd;
        while (lineStart <= content.Length)
        {
            int lineEnd = content.IndexOf('\n', lineStart);
            int contentEnd = lineEnd < 0 ? content.Length : lineEnd;
            string line = content.Substring(lineStart, contentEnd - lineStart).TrimEnd('\r');

            if (string.Equals(line, Delimiter, StringComparison.Ordinal))
            {
                closingLineStart = lineStart;
                return true;
            }

            if (lineEnd < 0)
            {
                return false;
            }

            lineStart = lineEnd + 1;
        }

        return false;
    }

    private static string DetectNewline(string content)
        => content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
