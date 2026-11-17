using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;

namespace Kouki.Obsidian;

/// <summary>
/// Контекст выполнения модуля Obsidian: файловая система vault плюс имя автора правок.
/// </summary>
/// <remarks>
/// <para>
/// Имя контекста — <c>obsidian</c>: по нему хост может выбрать этот контекст вместо
/// общего консольного, не заводя отдельного реестра.
/// </para>
/// <para>
/// Терминал и хранилище состояния контексту не нужны для работы с заметками, но
/// <see cref="BaseExecutionContext"/> требует их как часть контракта. Если хост их не дал,
/// используется безопасный «пустой» терминал и состояние в памяти: команды Obsidian
/// процессы не запускают.
/// </para>
/// </remarks>
public sealed class ObsidianExecutionContext : BaseExecutionContext
{
    /// <summary>Имя контекста модуля.</summary>
    public const string ContextName = "obsidian";

    /// <summary>
    /// Создаёт контекст Obsidian.
    /// </summary>
    /// <param name="fileSystem">Файловая система vault.</param>
    /// <param name="terminal">Терминал хоста; <c>null</c> — пустой терминал модуля.</param>
    /// <param name="stateStore">Хранилище состояния; <c>null</c> — состояние в памяти.</param>
    /// <param name="services">Провайдер DI хоста, если есть.</param>
    /// <param name="author">Автор правок; <c>null</c> — <see cref="ObsidianOptions.DefaultAuthorName"/>.</param>
    public ObsidianExecutionContext(
        ObsidianFileSystem fileSystem,
        ITerminal? terminal = null,
        IStateStore? stateStore = null,
        IServiceProvider? services = null,
        string? author = null)
        : base(
            ContextName,
            fileSystem ?? throw new ArgumentNullException(nameof(fileSystem)),
            terminal ?? UnsupportedTerminal.Instance,
            stateStore ?? new InMemoryStateStore(),
            services)
    {
        ObsidianFileSystem = fileSystem;
        Author = string.IsNullOrWhiteSpace(author) ? ObsidianOptions.DefaultAuthorName : author.Trim();

        AddService(fileSystem);
        AddService<IFileSystem>(fileSystem);
        AddService<ITextFileSystem>(fileSystem);
        AddService<IJsonFileSystem>(fileSystem);
    }

    /// <summary>Создаёт контекст по настройкам модуля.</summary>
    /// <param name="options">Настройки Obsidian.</param>
    public ObsidianExecutionContext(ObsidianOptions options)
        : this(
            new ObsidianFileSystem(options ?? throw new ArgumentNullException(nameof(options))),
            author: options.ResolveAuthor())
    {
    }

    /// <summary>Создаёт контекст с явным автором.</summary>
    /// <param name="fileSystem">Файловая система vault.</param>
    /// <param name="author">Автор правок.</param>
    public ObsidianExecutionContext(ObsidianFileSystem fileSystem, string author)
        : this(fileSystem, terminal: null, stateStore: null, services: null, author: author)
    {
    }

    /// <summary>Файловая система vault, к которой привязан контекст.</summary>
    public ObsidianFileSystem ObsidianFileSystem { get; }

    /// <summary>Автор, от имени которого пишутся изменения этого контекста.</summary>
    public string Author { get; }

    /// <summary>Терминал-заглушка: контекст Obsidian не запускает внешние процессы.</summary>
    private sealed class UnsupportedTerminal : ITerminal
    {
        public static UnsupportedTerminal Instance { get; } = new();

        public Task<string> RunCommandAsync(
            string command,
            string? workingDirectory = null,
            CancellationToken ct = default)
            => throw new NotSupportedException(
                "Контекст obsidian работает с заметками и не запускает внешние команды.");
    }
}
