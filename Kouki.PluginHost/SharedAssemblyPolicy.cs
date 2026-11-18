namespace Kouki.PluginHost;

/// <summary>
/// Решает, какие сборки загружаются из основного контекста, а не из каталога модуля.
/// </summary>
/// <remarks>
/// <para>
/// Общие сборки — контракты ядра и платформа: <c>Kouki.Shimi</c>, <c>Kouki.Mugura</c>,
/// <c>Kouki.Kagedama.Contracts</c>, <c>Kouki.PluginHost</c> (в нём <see cref="IKoukiWebModule"/>),
/// <c>Kouki.Yasabi</c>, <c>Kouki.Un</c>, <c>Kouki.Kagedama.Transport</c>,
/// <c>Microsoft.Extensions.*</c>,
/// <c>Microsoft.AspNetCore.*</c>, <c>System.*</c>. Они обязаны быть одним типом в процессе,
/// иначе контракт <see cref="Kouki.Kagedama.Contracts.Modules.IKoukiModule"/> из модуля
/// не совпадёт с контрактом ядра и <c>Activate</c> упадёт.
/// </para>
/// <para>
/// Всё остальное (включая приватные зависимости модуля с другой версией, чем в хосте)
/// резолвится из каталога модуля в его <c>AssemblyLoadContext</c>.
/// </para>
/// </remarks>
public static class SharedAssemblyPolicy
{
    /// <summary>Общие имена сборок.</summary>
    private static readonly string[] SharedNames =
    {
        "Shimi",
        "Kouki.Shimi",
        "Kouki.Mugura",
        "Kouki.Kagedama.Contracts",
        // Интерфейс веб-модуля живёт здесь: без shared-копии `is IKoukiWebModule` в хосте
        // даст false, и MapEndpoints модуля молча не вызовется.
        "Kouki.PluginHost",
        // Ядро после T142 живёт без compile-связей с модулями, но эти сборки — часть ядра:
        // типы из приватной копии (Yasabi.IClassifierCatalog, Un.ISpeechTranscriber,
        // Transport.ApiMapping) не совпадут с DI-регистрациями хоста, и endpoints модуля
        // упадут при первом запросе «Failure to infer one or more parameters».
        "Kouki.Yasabi",
        "Kouki.Un",
        "Kouki.Kagedama.Transport",
        // T144 П2: остальные сборки ядра, типы которых модули получают из DI. Приватная
        // копия Kagedama.Data даёт чужой SqliteSession, Kotae — свои интерфейсы ответчика,
        // Kagedama — свой KoukiHosting, Adapters.Console — свои адаптеры окружения.
        "Kouki.Kagedama.Data",
        "Kouki.Kotae",
        "Kouki.Kagedama",
        "Kouki.Adapters.Console",
        "netstandard",
        "mscorlib",
        "WindowsBase",
    };

    /// <summary>Префиксы имён сборок, которые всегда берутся из основного контекста.</summary>
    private static readonly string[] SharedPrefixes =
    {
        "System.",
        "Microsoft.Extensions.",
        "Microsoft.AspNetCore.",
    };

    /// <summary>
    /// Считается ли сборка общей (резолвится основным <c>AssemblyLoadContext</c>).
    /// </summary>
    /// <param name="assemblyName">Простое имя сборки или <c>null</c>.</param>
    /// <returns><c>true</c>, если сборку нельзя загружать из каталога модуля.</returns>
    public static bool IsShared(string? assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            return true;
        }

        foreach (string name in SharedNames)
        {
            if (string.Equals(name, assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string prefix in SharedPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
