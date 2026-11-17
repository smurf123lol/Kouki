using System.Text;
using System.Text.Json.Nodes;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;

namespace Kouki.Obsidian.Commands;

/*
 * Команды vault Obsidian — обычные команды Mugura, а не прямой доступ хоста к файлам.
 * Так HTTP, MCP и консоль получают одинаковые правила путей и одинаковый JSON.
 */

/// <summary>Список заметок vault с фильтром по подкаталогу и маске.</summary>
/// <param name="Subdirectory">Подкаталог внутри vault; пусто — весь vault.</param>
/// <param name="Pattern">Маска файлов; по умолчанию <c>*.md</c>.</param>
/// <param name="Mask">Синоним <paramref name="Pattern"/> для вызовов, где маску зовут mask.</param>
public sealed record ObsidianListCommand(
    string? Subdirectory = null,
    string? Pattern = null,
    string? Mask = null) : ICommand;

/// <summary>Отдаёт заметки vault, отсортированные по пути.</summary>
[Command(
    "obsidian_list",
    Description = "Показывает заметки vault Obsidian",
    Category = CommandCategory.FileOperations,
    Example = "покажи заметки Obsidian")]
public sealed class ObsidianListHandler(ObsidianFileSystem fileSystem) : ICommandHandler<ObsidianListCommand>
{
    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        ObsidianListCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        string? pattern = string.IsNullOrWhiteSpace(command.Pattern) ? command.Mask : command.Pattern;
        IReadOnlyList<string> notes = await fileSystem
            .ListNotesAsync(command.Subdirectory, pattern, cancellationToken)
            .ConfigureAwait(false);

        var array = new JsonArray();
        foreach (string note in notes)
        {
            array.Add(note);
        }

        return new JsonObject
        {
            ["count"] = notes.Count,
            ["notes"] = array,
            ["subdirectory"] = string.IsNullOrWhiteSpace(command.Subdirectory) ? null : command.Subdirectory,
            ["pattern"] = string.IsNullOrWhiteSpace(pattern)
                ? ObsidianFileSystem.DefaultNotePattern
                : pattern,
        };
    }
}

/// <summary>Чтение заметки как текста по пути или по метке <c>kouki_id</c>.</summary>
/// <param name="Path">Путь заметки относительно корня vault.</param>
/// <param name="Id">Метка <c>kouki_id</c>: находит заметку и после переименования файла.</param>
public sealed record ObsidianReadCommand(string? Path = null, string? Id = null) : ICommand;

/// <summary>Читает одну заметку vault.</summary>
[Command(
    "obsidian_read",
    Description = "Читает заметку vault Obsidian",
    Category = CommandCategory.FileOperations,
    Example = "прочитай заметку Inbox.md")]
public sealed class ObsidianReadHandler(ObsidianFileSystem fileSystem, ObsidianStore store)
    : ICommandHandler<ObsidianReadCommand>
{
    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        ObsidianReadCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!string.IsNullOrWhiteSpace(command.Id))
        {
            if (!Guid.TryParse(command.Id.Trim(), out Guid requestedId) || requestedId == Guid.Empty)
            {
                return new JsonObject
                {
                    ["found"] = false,
                    ["id"] = command.Id,
                    ["error"] = $"Некорректный kouki_id '{command.Id}': ожидается GUID.",
                };
            }

            string? byIdPath = await FindPathByKoukiIdAsync(requestedId, cancellationToken)
                .ConfigureAwait(false);
            if (byIdPath is null)
            {
                return new JsonObject
                {
                    ["found"] = false,
                    ["id"] = requestedId.ToString("D"),
                    ["error"] = $"Заметка с kouki_id '{requestedId:D}' не найдена в vault.",
                };
            }

            return await ReadAsync(byIdPath, requestedId, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(command.Path))
        {
            return new JsonObject
            {
                ["found"] = false,
                ["error"] = "Укажите path или id заметки.",
            };
        }

        string path = fileSystem.GetRelativePath(command.Path);
        bool exists = await fileSystem.ExistsAsync(path, cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            return new JsonObject
            {
                ["found"] = false,
                ["path"] = path,
                ["error"] = $"Заметка '{path}' не найдена в vault.",
            };
        }

        ObsidianNote? known = await store.GetNoteAsync(path, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(path, known?.KoukiId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonNode> ReadAsync(
        string path,
        Guid? koukiId,
        CancellationToken cancellationToken)
    {
        string content = await fileSystem.ReadTextAsync(path, ct: cancellationToken).ConfigureAwait(false);
        if (koukiId is null && ObsidianFrontmatter.TryReadKoukiId(content, out Guid fromFrontmatter))
        {
            koukiId = fromFrontmatter;
        }

        return new JsonObject
        {
            ["found"] = true,
            ["path"] = path,
            ["content"] = content,
            ["text"] = content,
            ["length"] = content.Length,
            ["hash"] = ObsidianDiff.Hash(content),
            ["koukiId"] = koukiId?.ToString("D"),
        };
    }

    /// <summary>
    /// Находит путь заметки по метке: сначала в базе модуля, затем перечитывая frontmatter
    /// файлов vault (заметку могли переименовать вне модуля — тогда путь обновляется).
    /// </summary>
    private async Task<string?> FindPathByKoukiIdAsync(Guid koukiId, CancellationToken cancellationToken)
    {
        ObsidianNote? note = await store.GetNoteByKoukiIdAsync(koukiId, cancellationToken).ConfigureAwait(false);
        if (note is not null
            && await fileSystem.ExistsAsync(note.Path, cancellationToken).ConfigureAwait(false))
        {
            return note.Path;
        }

        IReadOnlyList<string> candidates = await fileSystem
            .ListNotesAsync(ct: cancellationToken)
            .ConfigureAwait(false);
        foreach (string candidate in candidates)
        {
            string text = await fileSystem.ReadTextAsync(candidate, ct: cancellationToken).ConfigureAwait(false);
            if (!ObsidianFrontmatter.TryReadKoukiId(text, out Guid found) || found != koukiId)
            {
                continue;
            }

            if (note is not null)
            {
                await store.RelocateNoteAsync(koukiId, candidate, cancellationToken).ConfigureAwait(false);
            }

            return candidate;
        }

        return null;
    }
}

/// <summary>Создание или перезапись заметки.</summary>
/// <param name="Path">Путь заметки относительно корня vault.</param>
/// <param name="Content">Новый текст заметки.</param>
/// <param name="Text">Синоним <paramref name="Content"/> для вызовов, где текст зовут text.</param>
public sealed record ObsidianWriteCommand(string Path, string? Content = null, string? Text = null) : ICommand;

/// <summary>
/// Создаёт заметку (с меткой <c>kouki_id</c> во frontmatter) или перезаписывает существующую.
/// </summary>
/// <remarks>
/// Перезапись не добавляет метку задним числом: vault не «режется», меняется только тело
/// заметки. Каждая запись попадает в историю обратимым диффом.
/// </remarks>
[Command(
    "obsidian_write",
    Description = "Создаёт или перезаписывает заметку Obsidian",
    Category = CommandCategory.FileOperations,
    RequiresConfirmation = true,
    Example = "запиши в заметку Inbox.md список покупок")]
public sealed class ObsidianWriteHandler(
    ObsidianFileSystem fileSystem,
    ObsidianStore store,
    ObsidianOptions options) : ICommandHandler<ObsidianWriteCommand>
{
    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        ObsidianWriteCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        string path = fileSystem.GetRelativePath(command.Path);
        string content = command.Content ?? command.Text ?? string.Empty;
        bool exists = await fileSystem.ExistsAsync(path, cancellationToken).ConfigureAwait(false);

        string before = exists
            ? await fileSystem.ReadTextAsync(path, ct: cancellationToken).ConfigureAwait(false)
            : string.Empty;

        ObsidianNote? known = await store.GetNoteAsync(path, cancellationToken).ConfigureAwait(false);
        Guid koukiId = known?.KoukiId
            ?? (ObsidianFrontmatter.TryReadKoukiId(content, out Guid contentId) ? contentId : Guid.Empty);
        if (koukiId == Guid.Empty)
        {
            koukiId = ObsidianFrontmatter.TryReadKoukiId(before, out Guid existingId)
                ? existingId
                : Guid.NewGuid();
        }

        bool created = !exists;
        string after = created ? ObsidianFrontmatter.AddKoukiId(content, koukiId) : content;

        if (exists && string.Equals(before, after, StringComparison.Ordinal))
        {
            // Тот же текст — не новая правка: хеш не меняется, в changes ничего не пишется.
            return new JsonObject
            {
                ["written"] = true,
                ["created"] = false,
                ["changed"] = false,
                ["path"] = path,
                ["noteId"] = known?.Id.ToString("D"),
                ["koukiId"] = koukiId.ToString("D"),
                ["hashAfter"] = ObsidianDiff.Hash(after),
                ["length"] = after.Length,
                ["bytes"] = Encoding.UTF8.GetByteCount(after),
            };
        }

        await fileSystem.WriteTextAsync(path, after, ct: cancellationToken).ConfigureAwait(false);
        try
        {
            ObsidianEditResult edit = await store.SaveEditAsync(
                path,
                koukiId,
                ObsidianCommandAuthor.Resolve(context, options),
                created ? ObsidianChangeKinds.Create : ObsidianChangeKinds.Overwrite,
                before,
                after,
                cancellationToken).ConfigureAwait(false);

            return new JsonObject
            {
                ["written"] = true,
                ["created"] = created,
                ["changed"] = true,
                ["path"] = path,
                ["noteId"] = edit.Note.Id.ToString("D"),
                ["koukiId"] = edit.Note.KoukiId.ToString("D"),
                ["changeId"] = edit.Change.Id.ToString("D"),
                ["changeKind"] = edit.Change.ChangeKind,
                ["hashAfter"] = edit.Change.HashAfter,
                ["length"] = after.Length,
                ["bytes"] = Encoding.UTF8.GetByteCount(after),
            };
        }
        catch
        {
            // Файл уже изменён, а история не записалась — возвращаем прежнюю версию,
            // чтобы файл и база не разъехались.
            if (created)
            {
                string fullPath = fileSystem.GetFullPath(path);
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            else
            {
                await fileSystem.WriteTextAsync(path, before, ct: cancellationToken).ConfigureAwait(false);
            }

            throw;
        }
    }
}

/// <summary>Дописывание текста в конец заметки.</summary>
/// <param name="Path">Путь заметки относительно корня vault.</param>
/// <param name="Content">Текст, который дописывается в конец.</param>
/// <param name="Text">Синоним <paramref name="Content"/> для вызовов, где текст зовут text.</param>
public sealed record ObsidianAppendCommand(string Path, string? Content = null, string? Text = null) : ICommand;

/// <summary>Дописывает текст в конец существующей заметки и фиксирует правку диффом.</summary>
[Command(
    "obsidian_append",
    Description = "Дописывает текст в заметку Obsidian",
    Category = CommandCategory.FileOperations,
    RequiresConfirmation = true,
    Example = "допиши в заметку Inbox.md купить молоко")]
public sealed class ObsidianAppendHandler(
    ObsidianFileSystem fileSystem,
    ObsidianStore store,
    ObsidianOptions options) : ICommandHandler<ObsidianAppendCommand>
{
    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        ObsidianAppendCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        string path = fileSystem.GetRelativePath(command.Path);
        if (!await fileSystem.ExistsAsync(path, cancellationToken).ConfigureAwait(false))
        {
            return new JsonObject
            {
                ["appended"] = false,
                ["path"] = path,
                ["error"] = $"Заметка '{path}' не найдена: сначала создайте её командой obsidian_write.",
            };
        }

        string before = await fileSystem.ReadTextAsync(path, ct: cancellationToken).ConfigureAwait(false);
        string after = before + (command.Content ?? command.Text ?? string.Empty);

        ObsidianNote? known = await store.GetNoteAsync(path, cancellationToken).ConfigureAwait(false);
        Guid koukiId = known?.KoukiId
            ?? (ObsidianFrontmatter.TryReadKoukiId(before, out Guid existingId) ? existingId : Guid.NewGuid());

        await fileSystem.WriteTextAsync(path, after, ct: cancellationToken).ConfigureAwait(false);
        try
        {
            ObsidianEditResult edit = await store.SaveEditAsync(
                path,
                koukiId,
                ObsidianCommandAuthor.Resolve(context, options),
                ObsidianChangeKinds.Append,
                before,
                after,
                cancellationToken).ConfigureAwait(false);

            return new JsonObject
            {
                ["appended"] = true,
                ["changed"] = true,
                ["path"] = path,
                ["noteId"] = edit.Note.Id.ToString("D"),
                ["changeId"] = edit.Change.Id.ToString("D"),
                ["changeKind"] = edit.Change.ChangeKind,
                ["hashAfter"] = edit.Change.HashAfter,
                ["length"] = after.Length,
                ["bytes"] = Encoding.UTF8.GetByteCount(after),
            };
        }
        catch
        {
            await fileSystem.WriteTextAsync(path, before, ct: cancellationToken).ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>Определяет автора правки: контекст важнее настроек модуля.</summary>
internal static class ObsidianCommandAuthor
{
    public static string Resolve(IExecutionContext? context, ObsidianOptions options)
    {
        if (context is ObsidianExecutionContext obsidian
            && !string.IsNullOrWhiteSpace(obsidian.Author))
        {
            return obsidian.Author;
        }

        ObsidianOptions? fromContext = context?.GetService<ObsidianOptions>();
        if (fromContext is not null && !string.IsNullOrWhiteSpace(fromContext.Author))
        {
            return fromContext.ResolveAuthor();
        }

        return (options ?? throw new ArgumentNullException(nameof(options))).ResolveAuthor();
    }
}
