namespace Kouki.Obsidian;

/// <summary>
/// Настройки модуля Obsidian: где лежит vault, где модуль хранит собственную историю правок
/// и от чьего имени по умолчанию писать изменения.
/// </summary>
/// <remarks>
/// История живёт в отдельной базе модуля (<c>obsidian.sqlite</c>) и никогда не пишется
/// в общую <c>kouki.sqlite</c>: модуль должен оставаться переносимым и не зависеть
/// от хранилища предметных задач.
/// </remarks>
public sealed class ObsidianOptions
{
    /// <summary>Имя файла базы по умолчанию — рядом с vault, не внутри заметок.</summary>
    public const string DefaultDatabaseFileName = "obsidian.sqlite";

    /// <summary>Автор правки по умолчанию, если контекст не назвал своего.</summary>
    public const string DefaultAuthorName = "kouki";

    /// <summary>Создаёт настройки с путями по умолчанию (их нужно заполнить перед регистрацией).</summary>
    public ObsidianOptions()
    {
    }

    /// <summary>Создаёт настройки для vault в указанном каталоге.</summary>
    /// <param name="vaultPath">Корень vault — каталог с markdown-заметками.</param>
    public ObsidianOptions(string vaultPath)
    {
        VaultPath = vaultPath;
    }

    /// <summary>Создаёт настройки с явным путём к базе истории.</summary>
    /// <param name="vaultPath">Корень vault.</param>
    /// <param name="databasePath">Путь к <c>obsidian.sqlite</c>.</param>
    public ObsidianOptions(string vaultPath, string databasePath)
    {
        VaultPath = vaultPath;
        DatabasePath = databasePath;
    }

    /// <summary>Корень vault — каталог, за пределы которого файловые операции не выходят.</summary>
    public string? VaultPath { get; set; }

    /// <summary>
    /// Путь к собственной базе модуля. Пусто — <c>obsidian.sqlite</c> рядом с корнем vault:
    /// база истории не должна попадать в заметки и в git.
    /// </summary>
    public string? DatabasePath { get; set; }

    /// <summary>Автор правок по умолчанию; контекст может назвать своего.</summary>
    public string? Author { get; set; } = DefaultAuthorName;

    /// <summary>Синоним <see cref="VaultPath"/> для конфигурации, где корень зовут иначе.</summary>
    public string? VaultRoot
    {
        get => VaultPath;
        set => VaultPath = value;
    }

    /// <summary>Синоним <see cref="Author"/>: имя автора, если контекст его не задал.</summary>
    public string? DefaultAuthor
    {
        get => Author;
        set => Author = value;
    }

    /// <summary>
    /// Проверяет настройки и возвращает абсолютный путь к vault.
    /// </summary>
    /// <exception cref="InvalidOperationException">Путь к vault не задан.</exception>
    public string ResolveVaultPath()
    {
        if (string.IsNullOrWhiteSpace(VaultPath))
        {
            throw new InvalidOperationException(
                "Не задан ObsidianOptions.VaultPath: модулю Obsidian нужен корень vault.");
        }

        return Path.GetFullPath(VaultPath);
    }

    /// <summary>
    /// Возвращает абсолютный путь к базе истории: явный <see cref="DatabasePath"/> или
    /// <c>obsidian.sqlite</c> рядом с корнем vault.
    /// </summary>
    /// <remarks>Относительный <see cref="DatabasePath"/> тоже разрешается от корня vault,
    /// чтобы модуль не создавал файлы вне vault по текущему каталогу процесса. База по
    /// умолчанию лежит рядом с vault, а не в нём: заметки и история правок не смешиваются.</remarks>
    public string ResolveDatabasePath()
    {
        if (!string.IsNullOrWhiteSpace(DatabasePath))
        {
            string path = Path.IsPathRooted(DatabasePath)
                ? DatabasePath
                : Path.Combine(ResolveVaultPath(), DatabasePath);
            return Path.GetFullPath(path);
        }

        string vaultPath = ResolveVaultPath();
        string? parent = Path.GetDirectoryName(vaultPath);
        string baseDirectory = string.IsNullOrEmpty(parent) ? vaultPath : parent;
        return Path.GetFullPath(Path.Combine(baseDirectory, DefaultDatabaseFileName));
    }

    /// <summary>Автор по умолчанию с подстановкой человекочитаемого значения.</summary>
    public string ResolveAuthor()
        => string.IsNullOrWhiteSpace(Author) ? DefaultAuthorName : Author.Trim();
}
