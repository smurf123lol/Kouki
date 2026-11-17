using System.Text;
using System.Text.Json;
using Kouki.Shimi.ServiceAbstractions;

namespace Kouki.Obsidian;

/// <summary>
/// Файловая система vault: те же операции, что у <c>ConsoleFileSystem</c>, но корень —
/// каталог заметок Obsidian.
/// </summary>
/// <remarks>
/// <para>
/// Любой путь нормализуется относительно <see cref="RootPath"/> и затем проверяется:
/// выход за корень (через <c>..</c> или абсолютный путь) запрещён и приводит к
/// <see cref="UnauthorizedAccessException"/>. Это защищает vault от случайной записи
/// в соседние каталоги машины.
/// </para>
/// <para>
/// Модуль не «режет» vault: список заметок и дерево только читают каталог, а запись
/// добавляет <c>kouki_id</c> в frontmatter лишь при создании новой заметки.
/// </para>
/// </remarks>
public class ObsidianFileSystem : IFileSystem, ITextFileSystem, IJsonFileSystem
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Маска заметок Obsidian по умолчанию.</summary>
    public const string DefaultNotePattern = "*.md";

    private readonly string _rootPath;

    /// <summary>Создаёт файловую систему относительно текущего каталога (как консольный адаптер).</summary>
    public ObsidianFileSystem()
        : this((string?)null)
    {
    }

    /// <summary>Создаёт файловую систему с указанным корнем vault.</summary>
    /// <param name="rootPath">Корень vault; <c>null</c> — текущий рабочий каталог.</param>
    public ObsidianFileSystem(string? rootPath)
    {
        _rootPath = Path.GetFullPath(rootPath ?? Directory.GetCurrentDirectory());
    }

    /// <summary>Создаёт файловую систему по настройкам модуля.</summary>
    /// <param name="options">Настройки с путём к vault.</param>
    public ObsidianFileSystem(ObsidianOptions options)
        : this((options ?? throw new ArgumentNullException(nameof(options))).ResolveVaultPath())
    {
    }

    /// <summary>Корневой каталог vault, за пределы которого выходить нельзя.</summary>
    public string RootPath => _rootPath;

    /// <summary>
    /// Нормализует путь и проверяет, что он не выходит за корень vault.
    /// </summary>
    /// <param name="path">Относительный путь внутри vault.</param>
    /// <returns>Абсолютный путь.</returns>
    /// <exception cref="ArgumentException">Путь пуст.</exception>
    /// <exception cref="UnauthorizedAccessException">Путь выходит за корень vault.</exception>
    public string GetFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Путь не может быть пустым.", nameof(path));
        }

        string fullPath = Path.GetFullPath(Path.Combine(_rootPath, path));
        string relative = Path.GetRelativePath(_rootPath, fullPath);

        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw new UnauthorizedAccessException(
                $"Путь '{path}' выходит за пределы корневого каталога '{_rootPath}'.");
        }

        return fullPath;
    }

    /// <summary>
    /// Возвращает путь заметки относительно корня vault в виде, пригодном для хранения в БД
    /// (разделители — прямые слеши).
    /// </summary>
    /// <param name="path">Путь внутри vault.</param>
    public string GetRelativePath(string path)
    {
        string fullPath = GetFullPath(path);
        return ToRelativePath(fullPath);
    }

    /// <summary>
    /// Перечисляет заметки vault с необязательным фильтром по подкаталогу и маске.
    /// </summary>
    /// <param name="subdirectory">Подкаталог внутри vault; пусто — весь vault.</param>
    /// <param name="pattern">Маска файлов; по умолчанию <c>*.md</c>.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Относительные пути с прямыми слешами, отсортированные по алфавиту.</returns>
    public Task<IReadOnlyList<string>> ListNotesAsync(
        string? subdirectory = null,
        string? pattern = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string directory = string.IsNullOrWhiteSpace(subdirectory)
            ? _rootPath
            : GetFullPath(subdirectory);

        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Каталог не найден: {directory}");
        }

        string mask = string.IsNullOrWhiteSpace(pattern) ? DefaultNotePattern : pattern.Trim();
        List<string> notes = Directory
            .EnumerateFiles(directory, mask, SearchOption.AllDirectories)
            .Select(ToRelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult<IReadOnlyList<string>>(notes);
    }

    // IFileSystem

    /// <inheritdoc />
    public Task<byte[]> ReadBytesAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(File.ReadAllBytes(GetFullPath(path)));
    }

    /// <inheritdoc />
    public Task WriteBytesAsync(string path, byte[] data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();

        string fullPath = GetFullPath(path);
        EnsureDirectory(fullPath);
        File.WriteAllBytes(fullPath, data);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string fullPath = GetFullPath(path);
        return Task.FromResult(File.Exists(fullPath) || Directory.Exists(fullPath));
    }

    /// <inheritdoc />
    public Task<string> GetTreeAsync(string path, bool showFiles, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string fullPath = GetFullPath(path);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Каталог не найден: {fullPath}");
        }

        return Task.FromResult(BuildTree(fullPath, string.Empty, showFiles, ct));
    }

    // ITextFileSystem

    /// <inheritdoc />
    public Task<string> ReadTextAsync(string path, Encoding? encoding = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(File.ReadAllText(GetFullPath(path), encoding ?? Encoding.UTF8));
    }

    /// <inheritdoc />
    public Task WriteTextAsync(string path, string content, Encoding? encoding = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ct.ThrowIfCancellationRequested();

        string fullPath = GetFullPath(path);
        EnsureDirectory(fullPath);
        // Заметки vault пишутся без BOM: frontmatter должен начинаться с байта 0,
        // иначе сторонние редакторы не увидят метку kouki_id в первой строке.
        File.WriteAllText(fullPath, content, encoding ?? Utf8NoBom);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AppendTextAsync(string path, string content, Encoding? encoding = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ct.ThrowIfCancellationRequested();

        string fullPath = GetFullPath(path);
        EnsureDirectory(fullPath);
        File.AppendAllText(fullPath, content, encoding ?? Utf8NoBom);
        return Task.CompletedTask;
    }

    // IJsonFileSystem

    /// <inheritdoc />
    public async Task<T> ReadJsonAsync<T>(string path, JsonSerializerOptions? options = null, CancellationToken ct = default)
    {
        string json = await ReadTextAsync(path, ct: ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(json, options)
            ?? throw new InvalidOperationException($"Файл '{path}' содержит null вместо ожидаемого объекта.");
    }

    /// <inheritdoc />
    public async Task WriteJsonAsync<T>(string path, T data, JsonSerializerOptions? options = null, CancellationToken ct = default)
    {
        string json = JsonSerializer.Serialize(data, options);
        await WriteTextAsync(path, json, ct: ct).ConfigureAwait(false);
    }

    private string ToRelativePath(string fullPath)
    {
        string relative = Path.GetRelativePath(_rootPath, fullPath);
        return relative.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
    }

    private static string BuildTree(string path, string indent, bool showFiles, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var builder = new StringBuilder();
        string[] directories = Directory.GetDirectories(path);
        string[] files = showFiles ? Directory.GetFiles(path) : Array.Empty<string>();

        foreach (string directory in directories)
        {
            builder.AppendLine($"{indent}├── {Path.GetFileName(directory)}/");
            builder.Append(BuildTree(directory, indent + "│   ", showFiles, ct));
        }

        for (int index = 0; index < files.Length; index++)
        {
            string prefix = index == files.Length - 1 ? "└── " : "├── ";
            builder.AppendLine($"{indent}{prefix}{Path.GetFileName(files[index])}");
        }

        return builder.ToString();
    }

    /// <summary>Создаёт каталог назначения, чтобы запись в новый подкаталог не падала.</summary>
    private static void EnsureDirectory(string fullPath)
    {
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
