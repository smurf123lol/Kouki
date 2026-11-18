namespace Kouki.PluginHost;

/// <summary>Содержимое <c>module.json</c>.</summary>
internal sealed class ModuleManifest
{
    public string? Id { get; set; }

    public string? Version { get; set; }

    public int ApiVersion { get; set; }

    public string? EntryAssembly { get; set; }

    public string? EntryType { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Ограничение поверхностей; <c>null</c> — модуль поверхностей не сужает.</summary>
    public IReadOnlyList<string>? Surfaces { get; set; }

    /// <summary>
    /// Объявленные возможности модуля (T144): провайдеры/читатели хуков, владение БД,
    /// требование аутентификации. Ядро сверяет объявленное с реализацией.
    /// </summary>
    public ModuleCapabilities? Capabilities { get; set; }
}
