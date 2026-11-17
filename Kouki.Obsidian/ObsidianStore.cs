using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Kouki.Obsidian;

/// <summary>Заметка vault, известная истории модуля.</summary>
/// <param name="Id">Идентификатор заметки в базе модуля — он же <c>kouki_id</c>.</param>
/// <param name="Path">Путь относительно корня vault (прямые слеши).</param>
/// <param name="KoukiId">Метка <c>kouki_id</c> из frontmatter (совпадает с <paramref name="Id"/>).</param>
/// <param name="CreatedAt">Когда модуль впервые увидел заметку.</param>
/// <param name="UpdatedAt">Когда модуль последний раз записывал заметку.</param>
public sealed record ObsidianNote(
    Guid Id,
    string Path,
    Guid KoukiId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Одна правка заметки: обратимый дифф, хеши версий и автор.</summary>
/// <param name="Id">Идентификатор правки.</param>
/// <param name="NoteId">Заметка, к которой относится правка.</param>
/// <param name="Author">Кто сделал правку.</param>
/// <param name="CreatedAt">Время правки.</param>
/// <param name="ChangeKind">Вид правки: создание, перезапись или дописывание.</param>
/// <param name="HashBefore">SHA-256 текста до правки; <c>null</c> при создании заметки.</param>
/// <param name="HashAfter">SHA-256 текста после правки.</param>
/// <param name="ForwardDiff">Дифф «до → после»; <c>null</c> при создании заметки.</param>
/// <param name="ReverseDiff">Дифф «после → до».</param>
public sealed record ObsidianChange(
    Guid Id,
    Guid NoteId,
    string Author,
    DateTimeOffset CreatedAt,
    string ChangeKind,
    string? HashBefore,
    string HashAfter,
    string? ForwardDiff,
    string ReverseDiff);

/// <summary>Правка в человекочитаемом виде: кто и как изменил заметку.</summary>
/// <param name="Author">Автор правки.</param>
/// <param name="ChangeKind">Вид правки.</param>
/// <param name="CreatedAt">Время правки.</param>
public sealed record ObsidianEditAuthor(string Author, string ChangeKind, DateTimeOffset CreatedAt);

/// <summary>Результат одной записи: заметка, правка и признак создания.</summary>
/// <param name="Note">Заметка в базе модуля.</param>
/// <param name="Change">Записанная правка.</param>
/// <param name="Created">Была ли заметка создана этой записью.</param>
public sealed record ObsidianEditResult(ObsidianNote Note, ObsidianChange Change, bool Created);

/// <summary>Восстановленный исходный текст и авторы всех правок по порядку.</summary>
/// <param name="OriginalText">Текст заметки до первой правки.</param>
/// <param name="Changes">Правки в хронологическом порядке.</param>
/// <param name="Authors">Авторы правок в том же порядке.</param>
/// <param name="Edits">Правки с автором и видом изменения.</param>
public sealed record ObsidianRestoration(
    string OriginalText,
    IReadOnlyList<ObsidianChange> Changes,
    IReadOnlyList<string> Authors,
    IReadOnlyList<ObsidianEditAuthor> Edits);

/// <summary>
/// Собственное хранилище модуля Obsidian — SQLite-файл <c>obsidian.sqlite</c>.
/// </summary>
/// <remarks>
/// <para>
/// Схема идемпотентна (<c>CREATE TABLE IF NOT EXISTS</c>), режим журнала — WAL:
/// историю может читать один процесс, пока другой пишет. Модуль не открывает
/// <c>kouki.sqlite</c> и не зависит от хранилища задач.
/// </para>
/// <para>
/// В <c>changes</c> лежат только диффы и хеши версий, а не полные копии документа.
/// <see cref="ReconstructOriginalAsync(Guid,string,CancellationToken)"/> идёт по обратным
/// диффам от текущего текста к исходному и попутно отдаёт автора каждой правки.
/// </para>
/// </remarks>
public sealed class ObsidianStore
{
    /// <summary>Имя файла базы модуля.</summary>
    public const string FileName = ObsidianOptions.DefaultDatabaseFileName;

    /// <summary>Сколько миллисекунд SQLite ждёт освобождения блокировки.</summary>
    public const int BusyTimeoutMilliseconds = 5000;

    private const string Schema = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS notes (
            id           TEXT PRIMARY KEY,   -- kouki_id заметки
            path         TEXT NOT NULL UNIQUE,
            current_hash TEXT NOT NULL,
            created_at   TEXT NOT NULL,
            updated_at   TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS changes (
            id            TEXT PRIMARY KEY,
            note_id       TEXT NOT NULL REFERENCES notes (id) ON DELETE CASCADE,
            author        TEXT NOT NULL,     -- кто внёс правку
            created_at    TEXT NOT NULL,
            operation     TEXT NOT NULL,     -- create | overwrite | append
            before_hash   TEXT NULL,         -- null при create
            after_hash    TEXT NOT NULL,
            forward_diff  TEXT NULL,         -- от before к after; null при create
            reverse_diff  TEXT NOT NULL      -- от after к before
        );

        CREATE INDEX IF NOT EXISTS ix_changes_note_created
            ON changes (note_id, created_at);
        """;

    private readonly object _initializationGate = new();
    private readonly string _connectionString;
    private volatile bool _initialized;

    /// <summary>Создаёт хранилище для файла базы.</summary>
    /// <param name="databasePath">Путь к <c>obsidian.sqlite</c>.</param>
    public ObsidianStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
        }.ToString();
    }

    /// <summary>Создаёт хранилище по настройкам модуля.</summary>
    /// <param name="options">Настройки Obsidian.</param>
    public ObsidianStore(ObsidianOptions options)
        : this((options ?? throw new ArgumentNullException(nameof(options))).ResolveDatabasePath())
    {
    }

    /// <summary>Абсолютный путь к базе модуля.</summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Создаёт каталог и схему, если их ещё нет. Повторный вызов ничего не меняет.
    /// </summary>
    public void Initialize()
    {
        lock (_initializationGate)
        {
            if (_initialized)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = Schema;
            command.ExecuteNonQuery();

            _initialized = true;
        }
    }

    /// <summary>
    /// Асинхронный синоним <see cref="Initialize"/>: удобно в стартовой инициализации хоста.
    /// </summary>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Initialize();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Возвращает заметку по пути; <c>null</c>, если модуль её ещё не видел.
    /// </summary>
    public async Task<ObsidianNote?> GetNoteAsync(string path, CancellationToken ct = default)
    {
        string normalized = NormalizePath(path);

        await using SqliteConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        return await FindNoteAsync(connection, null, normalized, ct).ConfigureAwait(false);
    }

    /// <summary>Возвращает заметку по идентификатору записи.</summary>
    public async Task<ObsidianNote?> GetNoteByIdAsync(Guid noteId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(ct).ConfigureAwait(false);

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, path, created_at, updated_at FROM notes WHERE id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", noteId.ToString("D"));

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadNote(reader) : null;
    }

    /// <summary>
    /// Возвращает заметку по метке <c>kouki_id</c>: метка — первичный ключ схемы, поэтому
    /// это тот же поиск, что <see cref="GetNoteByIdAsync"/>; имя — для ясности команд.
    /// </summary>
    public Task<ObsidianNote?> GetNoteByKoukiIdAsync(Guid koukiId, CancellationToken ct = default)
    {
        if (koukiId == Guid.Empty)
        {
            throw new ArgumentException("Метка kouki_id не может быть пустой.", nameof(koukiId));
        }

        return GetNoteByIdAsync(koukiId, ct);
    }

    /// <summary>
    /// Переносит запись истории на новый путь: файл переименовали вне модуля, метка прежняя.
    /// </summary>
    /// <param name="noteId">Заметка в базе модуля (она же <c>kouki_id</c>).</param>
    /// <param name="path">Новый путь относительно vault.</param>
    /// <param name="ct">Токен отмены.</param>
    public async Task<ObsidianNote> RelocateNoteAsync(
        Guid noteId,
        string path,
        CancellationToken ct = default)
    {
        string normalizedPath = NormalizePath(path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using SqliteConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        ObsidianNote? note = await FindNoteByIdAsync(connection, transaction, noteId, ct).ConfigureAwait(false);
        if (note is null)
        {
            throw new InvalidOperationException($"Заметка {noteId} не найдена в истории obsidian.sqlite.");
        }

        await using (SqliteCommand update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText =
                "UPDATE notes SET path = $path, updated_at = $updated_at WHERE id = $id;";
            update.Parameters.AddWithValue("$id", noteId.ToString("D"));
            update.Parameters.AddWithValue("$path", normalizedPath);
            update.Parameters.AddWithValue("$updated_at", FormatTimestamp(now));
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return note with { Path = normalizedPath, UpdatedAt = now };
    }

    /// <summary>Возвращает правки заметки в хронологическом порядке.</summary>
    public async Task<IReadOnlyList<ObsidianChange>> GetHistoryAsync(Guid noteId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        return await GetChangesCoreAsync(connection, null, noteId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Записывает правку: обновляет (или создаёт) заметку и добавляет строку в <c>changes</c>
    /// в одной транзакции.
    /// </summary>
    /// <param name="path">Путь заметки относительно vault.</param>
    /// <param name="koukiId">Метка <c>kouki_id</c>.</param>
    /// <param name="author">Автор правки.</param>
    /// <param name="changeKind">Вид правки: <see cref="ObsidianChangeKinds"/>.</param>
    /// <param name="beforeText">Текст до правки.</param>
    /// <param name="afterText">Текст после правки.</param>
    /// <param name="ct">Токен отмены.</param>
    public async Task<ObsidianEditResult> SaveEditAsync(
        string path,
        Guid koukiId,
        string author,
        string changeKind,
        string beforeText,
        string afterText,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(beforeText);
        ArgumentNullException.ThrowIfNull(afterText);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        ArgumentException.ThrowIfNullOrWhiteSpace(changeKind);
        if (koukiId == Guid.Empty)
        {
            throw new ArgumentException("Метка kouki_id не может быть пустой.", nameof(koukiId));
        }

        string normalizedPath = NormalizePath(path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using SqliteConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        string hashAfter = ObsidianDiff.Hash(afterText);
        ObsidianNote? existing = await FindNoteAsync(connection, transaction, normalizedPath, ct).ConfigureAwait(false);
        if (existing is null)
        {
            // Метка могла быть уже известна базе по другой записи — путь переносится за меткой.
            existing = await FindNoteByIdAsync(connection, transaction, koukiId, ct).ConfigureAwait(false);
        }

        bool created = existing is null;

        ObsidianNote note;
        if (existing is null)
        {
            note = new ObsidianNote(koukiId, normalizedPath, koukiId, now, now);
            await using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO notes (id, path, current_hash, created_at, updated_at) " +
                "VALUES ($id, $path, $current_hash, $created_at, $updated_at);";
            AddNoteParameters(insert, note, hashAfter);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        else
        {
            // Путь — ключ заметки: метку от существующей записи не подменяем.
            note = existing with { Path = normalizedPath, UpdatedAt = now };
            await using SqliteCommand update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText =
                "UPDATE notes SET path = $path, current_hash = $current_hash, " +
                "updated_at = $updated_at WHERE id = $id;";
            update.Parameters.AddWithValue("$id", note.Id.ToString("D"));
            update.Parameters.AddWithValue("$path", note.Path);
            update.Parameters.AddWithValue("$current_hash", hashAfter);
            update.Parameters.AddWithValue("$updated_at", FormatTimestamp(note.UpdatedAt));
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string operation = changeKind.Trim();
        bool isCreate = operation == ObsidianChangeKinds.Create;
        // При создании «до» — пустой документ: forward_diff не нужен (null),
        // а reverse_diff должен уметь вернуть пустой текст из созданного файла.
        ObsidianDiffPair diff = isCreate
            ? new ObsidianDiffPair(string.Empty, ObsidianDiff.Create(string.Empty, afterText).ReverseDiff)
            : ObsidianDiff.Create(beforeText, afterText);
        ObsidianChange change = new(
            Guid.NewGuid(),
            note.Id,
            author.Trim(),
            now,
            operation,
            isCreate ? null : ObsidianDiff.Hash(beforeText),
            hashAfter,
            isCreate ? null : diff.ForwardDiff,
            diff.ReverseDiff);

        await InsertChangeAsync(connection, transaction, change, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return new ObsidianEditResult(note, change, created);
    }

    /// <summary>
    /// Восстанавливает исходный текст заметки, идя по обратным диффам от текущей версии.
    /// </summary>
    /// <param name="noteId">Заметка в базе модуля.</param>
    /// <param name="currentText">Текущий текст заметки (обычно только что прочитанный из файла).</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Исходный текст, правки и авторы каждой правки.</returns>
    public async Task<ObsidianRestoration> ReconstructOriginalAsync(
        Guid noteId,
        string currentText,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(currentText);

        IReadOnlyList<ObsidianChange> changes = await GetHistoryAsync(noteId, ct).ConfigureAwait(false);
        string original = currentText;
        for (int index = changes.Count - 1; index >= 0; index--)
        {
            original = ObsidianDiff.ApplyReverse(original, changes[index].ReverseDiff);
        }

        return BuildRestoration(original, changes);
    }

    /// <summary>Восстанавливает исходный текст заметки по её пути.</summary>
    /// <param name="path">Путь заметки относительно vault.</param>
    /// <param name="currentText">Текущий текст заметки.</param>
    /// <param name="ct">Токен отмены.</param>
    public async Task<ObsidianRestoration> ReconstructOriginalAsync(
        string path,
        string currentText,
        CancellationToken ct = default)
    {
        ObsidianNote note = await GetRequiredNoteAsync(path, ct).ConfigureAwait(false);
        return await ReconstructOriginalAsync(note.Id, currentText, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Читает текущий текст из vault и восстанавливает исходный текст заметки.
    /// </summary>
    /// <param name="path">Путь заметки относительно vault.</param>
    /// <param name="fileSystem">Файловая система vault.</param>
    /// <param name="ct">Токен отмены.</param>
    public async Task<ObsidianRestoration> ReconstructOriginalAsync(
        string path,
        ObsidianFileSystem fileSystem,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        string currentText = await fileSystem.ReadTextAsync(path, ct: ct).ConfigureAwait(false);
        return await ReconstructOriginalAsync(path, currentText, ct).ConfigureAwait(false);
    }

    /// <summary>Нормализует путь для хранения: прямые слеши и без ведущего <c>./</c>.</summary>
    public static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string normalized = path.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0)
        {
            throw new ArgumentException("Путь заметки не может быть пустым.", nameof(path));
        }

        return normalized;
    }

    private static ObsidianRestoration BuildRestoration(
        string original,
        IReadOnlyList<ObsidianChange> changes)
    {
        var authors = changes.Select(change => change.Author).ToList();
        var edits = changes
            .Select(change => new ObsidianEditAuthor(change.Author, change.ChangeKind, change.CreatedAt))
            .ToList();

        return new ObsidianRestoration(original, changes, authors, edits);
    }

    private async Task<ObsidianNote> GetRequiredNoteAsync(string path, CancellationToken ct)
    {
        ObsidianNote? note = await GetNoteAsync(path, ct).ConfigureAwait(false);
        return note ?? throw new InvalidOperationException(
            $"Заметка '{NormalizePath(path)}' не найдена в истории obsidian.sqlite.");
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        EnsureInitialized();

        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return connection;
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        Initialize();
    }

    private static async Task<ObsidianNote?> FindNoteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string path,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT id, path, created_at, updated_at FROM notes WHERE path = $path LIMIT 1;";
        command.Parameters.AddWithValue("$path", path);

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadNote(reader) : null;
    }

    private static async Task<ObsidianNote?> FindNoteByIdAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid noteId,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT id, path, created_at, updated_at FROM notes WHERE id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", noteId.ToString("D"));

        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadNote(reader) : null;
    }

    private static async Task<IReadOnlyList<ObsidianChange>> GetChangesCoreAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid noteId,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT id, note_id, author, created_at, operation, before_hash, after_hash, " +
            "forward_diff, reverse_diff FROM changes WHERE note_id = $note_id " +
            "ORDER BY created_at ASC, rowid ASC;";
        command.Parameters.AddWithValue("$note_id", noteId.ToString("D"));

        var changes = new List<ObsidianChange>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            changes.Add(ReadChange(reader));
        }

        return changes;
    }

    private static async Task InsertChangeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ObsidianChange change,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO changes (id, note_id, author, created_at, operation, before_hash, " +
            "after_hash, forward_diff, reverse_diff) " +
            "VALUES ($id, $note_id, $author, $created_at, $operation, $before_hash, " +
            "$after_hash, $forward_diff, $reverse_diff);";
        command.Parameters.AddWithValue("$id", change.Id.ToString("D"));
        command.Parameters.AddWithValue("$note_id", change.NoteId.ToString("D"));
        command.Parameters.AddWithValue("$author", change.Author);
        command.Parameters.AddWithValue("$created_at", FormatTimestamp(change.CreatedAt));
        command.Parameters.AddWithValue("$operation", change.ChangeKind);
        command.Parameters.AddWithValue(
            "$before_hash",
            change.HashBefore is null ? DBNull.Value : change.HashBefore);
        command.Parameters.AddWithValue("$after_hash", change.HashAfter);
        command.Parameters.AddWithValue(
            "$forward_diff",
            change.ForwardDiff is null ? DBNull.Value : change.ForwardDiff);
        command.Parameters.AddWithValue("$reverse_diff", change.ReverseDiff);

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddNoteParameters(SqliteCommand command, ObsidianNote note, string currentHash)
    {
        command.Parameters.AddWithValue("$id", note.Id.ToString("D"));
        command.Parameters.AddWithValue("$path", note.Path);
        command.Parameters.AddWithValue("$current_hash", currentHash);
        command.Parameters.AddWithValue("$created_at", FormatTimestamp(note.CreatedAt));
        command.Parameters.AddWithValue("$updated_at", FormatTimestamp(note.UpdatedAt));
    }

    private static ObsidianNote ReadNote(SqliteDataReader reader)
    {
        Guid id = Guid.Parse(reader.GetString(0));
        return new(
            id,
            reader.GetString(1),
            id,
            ParseTimestamp(reader.GetString(2)),
            ParseTimestamp(reader.GetString(3)));
    }

    private static ObsidianChange ReadChange(SqliteDataReader reader)
        => new(
            Guid.Parse(reader.GetString(0)),
            Guid.Parse(reader.GetString(1)),
            reader.GetString(2),
            ParseTimestamp(reader.GetString(3)),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8));

    private static string FormatTimestamp(DateTimeOffset value)
        => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

/// <summary>Виды правок, которые пишутся в <c>changes.operation</c>.</summary>
public static class ObsidianChangeKinds
{
    /// <summary>Заметка создана модулем (frontmatter получил <c>kouki_id</c>).</summary>
    public const string Create = "create";

    /// <summary>Существующая заметка перезаписана целиком.</summary>
    public const string Overwrite = "overwrite";

    /// <summary>В конец существующей заметки дописан текст.</summary>
    public const string Append = "append";
}
