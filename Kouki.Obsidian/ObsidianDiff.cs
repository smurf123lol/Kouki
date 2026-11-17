using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kouki.Obsidian;

/// <summary>
/// Обратимый дифф текста: одна замена между общим префиксом и общим суффиксом.
/// </summary>
/// <remarks>
/// <para>
/// Формат намеренно простой и самодостаточный: смещение в символах, сколько символов
/// удалить и что вставить. Неизменённые части документа в дифф не попадают, поэтому
/// для дописывания в конец хранится только добавленный хвост, а не копия всей заметки.
/// </para>
/// <para>
/// <see cref="Create"/> строит прямой дифф (<c>before → after</c>) и обратный
/// (<c>after → before</c>). Обратный дифф позволяет пройти историю назад и восстановить
/// исходный текст, не храня полных копий документа.
/// </para>
/// </remarks>
public static class ObsidianDiff
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Строит пару «прямой/обратный» дифф между двумя версиями текста.
    /// </summary>
    /// <param name="before">Текст до правки.</param>
    /// <param name="after">Текст после правки.</param>
    /// <returns>Сериализованные прямой и обратный диффы.</returns>
    public static ObsidianDiffPair Create(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        int prefix = CommonPrefixLength(before, after);

        int suffix = 0;
        int maxSuffix = Math.Min(before.Length, after.Length) - prefix;
        while (suffix < maxSuffix
               && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        string removed = before.Substring(prefix, before.Length - prefix - suffix);
        string inserted = after.Substring(prefix, after.Length - prefix - suffix);

        var forward = new ObsidianDiffDocument(prefix, removed.Length, inserted);
        var reverse = new ObsidianDiffDocument(prefix, inserted.Length, removed);

        return new ObsidianDiffPair(Serialize(forward), Serialize(reverse));
    }

    /// <summary>Применяет прямой дифф к тексту «до» и получает текст «после».</summary>
    public static string ApplyForward(string before, string forwardDiff)
        => Apply(before, forwardDiff);

    /// <summary>Применяет обратный дифф к тексту «после» и получает текст «до».</summary>
    public static string ApplyReverse(string after, string reverseDiff)
        => Apply(after, reverseDiff);

    /// <summary>SHA-256 текста в нижнем регистре — хеш версии документа.</summary>
    public static string Hash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Apply(string text, string diff)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(diff);

        ObsidianDiffDocument? document = JsonSerializer.Deserialize<ObsidianDiffDocument>(diff, SerializerOptions);
        if (document is null)
        {
            throw new InvalidOperationException("Дифф пуст: восстановить версию документа нельзя.");
        }

        if (document.Offset < 0 || document.Offset > text.Length)
        {
            throw new InvalidOperationException(
                $"Дифф указывает смещение {document.Offset}, а длина текста — {text.Length}.");
        }

        if (document.Remove < 0 || document.Offset + document.Remove > text.Length)
        {
            throw new InvalidOperationException(
                $"Дифф удаляет {document.Remove} символов со смещения {document.Offset}, " +
                $"но текст короче ({text.Length}).");
        }

        return string.Concat(
            text.AsSpan(0, document.Offset),
            document.Insert,
            text.AsSpan(document.Offset + document.Remove));
    }

    private static int CommonPrefixLength(string left, string right)
    {
        int length = Math.Min(left.Length, right.Length);
        int index = 0;
        while (index < length && left[index] == right[index])
        {
            index++;
        }

        return index;
    }

    private static string Serialize(ObsidianDiffDocument document)
        => JsonSerializer.Serialize(document, SerializerOptions);
}

/// <summary>Пара диффов одной правки: как применить изменение и как его отменить.</summary>
/// <param name="ForwardDiff">Дифф <c>before → after</c>.</param>
/// <param name="ReverseDiff">Дифф <c>after → before</c>.</param>
public sealed record ObsidianDiffPair(string ForwardDiff, string ReverseDiff);

/// <summary>Одна операция замены: удалить <see cref="Remove"/> символов и вставить <see cref="Insert"/>.</summary>
/// <param name="Offset">Смещение в тексте в символах.</param>
/// <param name="Remove">Сколько символов удалить.</param>
/// <param name="Insert">Что вставить вместо удалённого.</param>
public sealed record ObsidianDiffDocument(
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("remove")] int Remove,
    [property: JsonPropertyName("insert")] string Insert);
