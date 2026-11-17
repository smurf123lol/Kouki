using System.Text.Json.Nodes;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Registry;
using Kouki.Obsidian;
using Kouki.Obsidian.Commands;
using Kouki.Obsidian.DependencyInjection;
using Kouki.Shimi.Context;
using Kouki.Shimi.DependencyInjection;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests;

/// <summary>
/// Модуль Obsidian: адаптер vault, команды, собственная база истории и обратимая цепочка правок.
/// </summary>
public sealed class ObsidianModuleTests : IDisposable
{
    private readonly string _directory;
    private readonly ServiceProvider _provider;
    private readonly ObsidianFileSystem _fileSystem;
    private readonly ObsidianStore _store;
    private readonly ObsidianExecutionContext _context;
    private readonly IRouter _router;

    public ObsidianModuleTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "kouki-obsidian-tests",
            Guid.NewGuid().ToString("N"));
        string vaultPath = Path.Combine(_directory, "vault");
        Directory.CreateDirectory(vaultPath);

        var services = new ServiceCollection();
        services.AddSingleton<ICommandConfirmation, AllowAllConfirmation>();
        services.AddObsidian(new ObsidianOptions(vaultPath, Path.Combine(_directory, ObsidianStore.FileName))
        {
            Author = "alice",
        });

        _provider = services.BuildServiceProvider();
        _fileSystem = _provider.GetRequiredService<ObsidianFileSystem>();
        _store = _provider.GetRequiredService<ObsidianStore>();
        _context = _provider.GetRequiredService<ObsidianExecutionContext>();
        _router = _provider.GetRequiredService<IRouter>();
    }

    [Fact]
    public async Task AddObsidian_registers_adapter_store_and_context()
    {
        Assert.IsType<ObsidianFileSystem>(_provider.GetRequiredService<ITextFileSystem>());
        Assert.IsType<ObsidianFileSystem>(_provider.GetRequiredService<IFileSystem>());
        Assert.Same(_fileSystem, _context.FileSystem);
        Assert.Equal(ObsidianExecutionContext.ContextName, _context.Name);
        Assert.Equal("alice", _context.Author);
        Assert.Equal(ObsidianStore.FileName, Path.GetFileName(_store.DatabasePath));
        Assert.NotEqual("kouki.sqlite", Path.GetFileName(_store.DatabasePath));

        IContextRegistry registry = _provider.GetRequiredService<IContextRegistry>();
        Assert.Same(_context, registry.GetContext(ObsidianExecutionContext.ContextName));

        // Схема создаётся лениво, но после первого обращения файл уже существует.
        Assert.Null(await _store.GetNoteAsync("missing.md", CancellationToken.None));
        Assert.True(File.Exists(_store.DatabasePath));
    }

    [Fact]
    public async Task Store_schema_is_idempotent_and_uses_wal()
    {
        await _store.InitializeAsync();
        await _store.InitializeAsync();

        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = _store.DatabasePath }.ToString());
        await connection.OpenAsync();

        await using (SqliteCommand journal = connection.CreateCommand())
        {
            journal.CommandText = "PRAGMA journal_mode;";
            string? mode = (string?)await journal.ExecuteScalarAsync();
            Assert.Equal("wal", mode?.ToLowerInvariant());
        }

        Assert.Equal(
            new[] { "id", "path", "current_hash", "created_at", "updated_at" },
            await ReadColumnsAsync(connection, "notes"));
        Assert.Equal(
            new[]
            {
                "id", "note_id", "author", "created_at", "operation",
                "before_hash", "after_hash", "forward_diff", "reverse_diff",
            },
            await ReadColumnsAsync(connection, "changes"));
    }

    [Fact]
    public async Task Write_creates_note_change_and_kouki_id_frontmatter()
    {
        JsonNode? result = await _router.RouteAsync(
            "obsidian_write",
            new JsonObject
            {
                ["path"] = "notes/welcome.md",
                ["content"] = "# Привет\n\nПервая заметка.\n",
            },
            _context);

        Assert.True(result!["written"]!.GetValue<bool>());
        Assert.True(result["created"]!.GetValue<bool>());
        Assert.Equal("notes/welcome.md", result["path"]!.GetValue<string>());
        Assert.Equal(ObsidianChangeKinds.Create, result["changeKind"]!.GetValue<string>());

        string text = await _fileSystem.ReadTextAsync("notes/welcome.md");
        Assert.StartsWith("---", text, StringComparison.Ordinal);
        Assert.Contains("kouki_id:", text, StringComparison.Ordinal);
        Assert.Contains("# Привет", text, StringComparison.Ordinal);

        // Vault-файлы пишутся без BOM: frontmatter начинается с байта 0.
        byte[] raw = await File.ReadAllBytesAsync(_fileSystem.GetFullPath("notes/welcome.md"));
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        Assert.Equal((byte)'-', raw[0]);
        Assert.True(ObsidianFrontmatter.TryReadKoukiId(text, out Guid koukiId));
        Assert.NotEqual(Guid.Empty, koukiId);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/welcome.md"));
        Assert.Equal(koukiId, note.KoukiId);
        Assert.Equal("notes/welcome.md", note.Path);

        IReadOnlyList<ObsidianChange> changes = await _store.GetHistoryAsync(note.Id);
        ObsidianChange change = Assert.Single(changes);
        Assert.Equal("alice", change.Author);
        Assert.Equal(ObsidianChangeKinds.Create, change.ChangeKind);
        Assert.Equal(ObsidianDiff.Hash(text), change.HashAfter);
        Assert.Null(change.HashBefore);

        // При создании forward_diff не пишется: «до» — пустой документ.
        Assert.Null(change.ForwardDiff);

        // Обратный дифф возвращает файл к пустому тексту, а не хранит копию документа.
        Assert.Equal(string.Empty, ObsidianDiff.ApplyReverse(text, change.ReverseDiff));
        Assert.NotEqual(text, change.ReverseDiff);
    }

    [Fact]
    public async Task Append_adds_second_change_and_restores_original_text_and_authors()
    {
        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/today.md", ["content"] = "утро\n" },
            _context);

        string afterWrite = await _fileSystem.ReadTextAsync("notes/today.md");

        var bobContext = new ObsidianExecutionContext(_fileSystem, "bob");
        JsonNode? appended = await _router.RouteAsync(
            "obsidian_append",
            new JsonObject { ["path"] = "notes/today.md", ["content"] = "вечер\n" },
            bobContext);

        Assert.True(appended!["appended"]!.GetValue<bool>());
        Assert.Equal("notes/today.md", appended["path"]!.GetValue<string>());

        string current = await _fileSystem.ReadTextAsync("notes/today.md");
        Assert.Equal(afterWrite + "вечер\n", current);

        byte[] raw = await File.ReadAllBytesAsync(_fileSystem.GetFullPath("notes/today.md"));
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/today.md"));
        IReadOnlyList<ObsidianChange> changes = await _store.GetHistoryAsync(note.Id);
        Assert.Equal(2, changes.Count);
        Assert.Equal(new[] { "alice", "bob" }, changes.Select(change => change.Author));

        ObsidianRestoration restoration = await _store.ReconstructOriginalAsync(note.Id, current);
        Assert.Equal(string.Empty, restoration.OriginalText);
        Assert.Equal(new[] { "alice", "bob" }, restoration.Authors);
        Assert.Equal(new[] { ObsidianChangeKinds.Create, ObsidianChangeKinds.Append },
            restoration.Edits.Select(edit => edit.ChangeKind));

        // Обратный дифф последней правки возвращает текст ровно к состоянию после write.
        Assert.Equal(afterWrite, ObsidianDiff.ApplyReverse(current, changes[1].ReverseDiff));
    }

    [Fact]
    public async Task Reconstruct_restores_pre_existing_document_after_write_and_append()
    {
        const string original = "---\ntitle: Старая заметка\n---\n\nИсходный текст.\n";
        await _fileSystem.WriteTextAsync("notes/old.md", original);

        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/old.md", ["content"] = "Перезаписано.\n" },
            _context);

        await _router.RouteAsync(
            "obsidian_append",
            new JsonObject { ["path"] = "notes/old.md", ["content"] = "Дописано.\n" },
            new ObsidianExecutionContext(_fileSystem, "bob"));

        string current = await _fileSystem.ReadTextAsync("notes/old.md");
        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/old.md"));

        ObsidianRestoration restoration = await _store.ReconstructOriginalAsync("notes/old.md", _fileSystem);
        Assert.Equal(original, restoration.OriginalText);
        Assert.Equal(new[] { "alice", "bob" }, restoration.Authors);
        Assert.Equal("Перезаписано.\nДописано.\n", current);
    }

    [Fact]
    public void AddObsidian_registers_context_in_existing_shimi_registry()
    {
        var services = new ServiceCollection();
        services.AddShimiContext();
        services.AddObsidian(new ObsidianOptions(Path.Combine(_directory, "second-vault")));
        using ServiceProvider provider = services.BuildServiceProvider();

        ObsidianExecutionContext context = provider.GetRequiredService<ObsidianExecutionContext>();
        IContextRegistry registry = provider.GetRequiredService<IContextRegistry>();

        Assert.Same(context, registry.GetContext(ObsidianExecutionContext.ContextName));
    }

    [Fact]
    public async Task Write_into_new_note_preserves_existing_frontmatter_and_kouki_id()
    {
        Guid existingId = Guid.NewGuid();
        string content =
            $"---\ntitle: Заголовок\nkouki_id: {existingId:D}\n---\n\nТело заметки.\n";

        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/frontmatter.md", ["content"] = content },
            _context);

        string text = await _fileSystem.ReadTextAsync("notes/frontmatter.md");
        Assert.Contains("title: Заголовок", text, StringComparison.Ordinal);
        Assert.Contains($"kouki_id: {existingId:D}", text, StringComparison.Ordinal);
        Assert.Contains("Тело заметки.", text, StringComparison.Ordinal);

        ObsidianNote note = Assert.IsType<ObsidianNote>(
            await _store.GetNoteAsync("notes/frontmatter.md"));
        Assert.Equal(existingId, note.KoukiId);
    }

    [Fact]
    public async Task Paths_escaping_vault_throw_and_do_not_write_outside()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _fileSystem.ReadTextAsync("../outside.md"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _fileSystem.WriteTextAsync("../outside.md", "нельзя"));

        string outside = Path.Combine(_directory, "outside.md");
        Assert.False(File.Exists(outside));

        JsonNode? result = await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "../outside.md", ["content"] = "нельзя" },
            _context);

        Assert.NotNull(result!["error"]);
        Assert.Equal("UnauthorizedAccessException", result["type"]!.GetValue<string>());
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public async Task List_and_read_commands_return_json()
    {
        await _fileSystem.WriteTextAsync("notes/one.md", "один");
        await _fileSystem.WriteTextAsync("notes/two.txt", "два");
        await _fileSystem.WriteTextAsync("other/three.md", "три");

        JsonNode? list = await _router.RouteAsync(
            "obsidian_list",
            new JsonObject { ["path"] = "notes" },
            _context);

        Assert.Equal(1, list!["count"]!.GetValue<int>());
        Assert.Equal("notes", list["path"]!.GetValue<string>());
        Assert.Equal("notes/one.md", list["notes"]![0]!.GetValue<string>());

        JsonNode? root = await _router.RouteAsync("obsidian_list", new JsonObject(), _context);
        Assert.Equal(2, root!["count"]!.GetValue<int>());

        JsonNode? read = await _router.RouteAsync(
            "obsidian_read",
            new JsonObject { ["path"] = "notes/one.md" },
            _context);

        Assert.True(read!["found"]!.GetValue<bool>());
        Assert.Equal("один", read["content"]!.GetValue<string>());
        Assert.Equal(4, read["length"]!.GetValue<int>());
    }

    [Fact]
    public async Task List_with_unknown_argument_returns_error()
    {
        JsonNode? result = await _router.RouteAsync(
            "obsidian_list",
            new JsonObject { ["subdirectory"] = "notes", ["path"] = "notes" },
            _context);

        Assert.NotNull(result!["error"]);
        Assert.Contains("неизвестный аргумент 'subdirectory'", result["error"]!.GetValue<string>());
        Assert.Equal(0, result["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Write_and_append_require_confirmation()
    {
        CommandRegistry registry = _provider.GetRequiredService<CommandRegistry>();

        CommandEntry list = Assert.IsType<CommandEntry>(registry.GetEntry("obsidian_list"));
        CommandEntry read = Assert.IsType<CommandEntry>(registry.GetEntry("obsidian_read"));
        CommandEntry write = Assert.IsType<CommandEntry>(registry.GetEntry("obsidian_write"));
        CommandEntry append = Assert.IsType<CommandEntry>(registry.GetEntry("obsidian_append"));

        Assert.Equal(CommandCategory.FileOperations, list.Category);
        Assert.Equal(CommandCategory.FileOperations, read.Category);
        Assert.Equal(CommandCategory.FileOperations, write.Category);
        Assert.Equal(CommandCategory.FileOperations, append.Category);

        Assert.False(list.RequiresConfirmation);
        Assert.False(read.RequiresConfirmation);
        Assert.True(write.RequiresConfirmation);
        Assert.True(append.RequiresConfirmation);

        var services = new ServiceCollection();
        services.AddObsidian(new ObsidianOptions(_fileSystem.RootPath));
        using ServiceProvider provider = services.BuildServiceProvider();
        IRouter router = provider.GetRequiredService<IRouter>();
        var context = provider.GetRequiredService<ObsidianExecutionContext>();

        JsonNode? refused = await router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "refused.md", ["content"] = "нет" },
            context);

        Assert.True(refused!["requiresConfirmation"]!.GetValue<bool>());
        Assert.False(await _fileSystem.ExistsAsync("refused.md"));
    }

    [Fact]
    public async Task Write_existing_note_does_not_add_second_frontmatter()
    {
        await _fileSystem.WriteTextAsync("manual.md", "просто текст");

        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "manual.md", ["content"] = "новый текст" },
            _context);

        string text = await _fileSystem.ReadTextAsync("manual.md");
        Assert.Equal("новый текст", text);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("manual.md"));
        Assert.NotEqual(Guid.Empty, note.KoukiId);
    }

    [Fact]
    public async Task Read_by_kouki_id_finds_note_after_external_rename()
    {
        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/id.md", ["content"] = "тело\n" },
            _context);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/id.md"));

        JsonNode? byId = await _router.RouteAsync(
            "obsidian_read",
            new JsonObject { ["id"] = note.KoukiId.ToString("D") },
            _context);
        Assert.True(byId!["found"]!.GetValue<bool>());
        Assert.Equal("notes/id.md", byId["path"]!.GetValue<string>());

        // Файл переименован вне модуля: метка во frontmatter остаётся прежней.
        File.Move(
            _fileSystem.GetFullPath("notes/id.md"),
            _fileSystem.GetFullPath("notes/renamed.md"));

        JsonNode? found = await _router.RouteAsync(
            "obsidian_read",
            new JsonObject { ["id"] = note.KoukiId.ToString("D") },
            _context);
        Assert.True(found!["found"]!.GetValue<bool>());
        Assert.Equal("notes/renamed.md", found["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task Write_same_content_does_not_add_new_change()
    {
        await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/same.md", ["content"] = "текст\n" },
            _context);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/same.md"));
        string current = await _fileSystem.ReadTextAsync("notes/same.md");
        int changesBefore = (await _store.GetHistoryAsync(note.Id)).Count;

        JsonNode? again = await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/same.md", ["content"] = "текст\n" },
            _context);

        Assert.True(again!["written"]!.GetValue<bool>());
        Assert.False(again["created"]!.GetValue<bool>());
        Assert.False(again["changed"]!.GetValue<bool>());
        Assert.Equal(changesBefore, (await _store.GetHistoryAsync(note.Id)).Count);
        Assert.Equal(current, await _fileSystem.ReadTextAsync("notes/same.md"));
        Assert.True(ObsidianFrontmatter.HasKoukiId(current));
    }

    [Fact]
    public async Task Write_overwrite_preserves_kouki_id_frontmatter()
    {
        JsonNode? first = await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/keep-id.md", ["content"] = "версия 1\n" },
            _context);
        string koukiId = first!["koukiId"]!.GetValue<string>();

        JsonNode? second = await _router.RouteAsync(
            "obsidian_write",
            new JsonObject { ["path"] = "notes/keep-id.md", ["content"] = "версия 2\n" },
            _context);

        Assert.True(second!["changed"]!.GetValue<bool>());
        string text = await _fileSystem.ReadTextAsync("notes/keep-id.md");
        Assert.Contains($"kouki_id: {koukiId}", text);
        Assert.Contains("версия 2", text);
        Assert.True(ObsidianFrontmatter.TryReadKoukiId(text, out Guid read));
        Assert.Equal(Guid.Parse(koukiId), read);

        ObsidianNote note = Assert.IsType<ObsidianNote>(await _store.GetNoteAsync("notes/keep-id.md"));
        IReadOnlyList<ObsidianChange> history = await _store.GetHistoryAsync(note.Id);
        Assert.Equal(ObsidianChangeKinds.Create, history[0].ChangeKind);
        Assert.Equal(ObsidianChangeKinds.Overwrite, history[^1].ChangeKind);
        Assert.NotNull(history[^1].ForwardDiff);
    }

    [Fact]
    public async Task Append_to_missing_note_returns_error_without_creating_file()
    {
        JsonNode? result = await _router.RouteAsync(
            "obsidian_append",
            new JsonObject { ["path"] = "notes/missing.md", ["content"] = "x" },
            _context);

        Assert.False(result!["appended"]!.GetValue<bool>());
        Assert.NotNull(result["error"]);
        Assert.False(await _fileSystem.ExistsAsync("notes/missing.md"));
    }

    [Fact]
    public void Default_database_path_is_next_to_vault()
    {
        string vaultPath = Path.Combine(_directory, "options-vault");
        var options = new ObsidianOptions(vaultPath);

        string databasePath = options.ResolveDatabasePath();

        Assert.Equal(_directory, Path.GetDirectoryName(databasePath));
        Assert.Equal(ObsidianStore.FileName, Path.GetFileName(databasePath));
    }

    private static async Task<string[]> ReadColumnsAsync(SqliteConnection connection, string table)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";

        var columns = new List<string>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(1));
        }

        return columns.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _provider.Dispose();

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный каталог стенда мог остаться занятым — тест от этого не зависит.
        }
    }
}
