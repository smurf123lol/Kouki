using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Версия контракта модулей, которую принимает хост.
/// </summary>
/// <remarks>
/// Хост принимает модули с <see cref="Version"/> == 1; всё остальное — fail-closed
/// (модуль помечается <c>failed</c>) и не роняет хост. Увеличение версии контракта —
/// отдельное решение с миграцией модулей.
/// </remarks>
public static class KoukiModuleContract
{
    /// <summary>Текущая версия контракта модуля, поддерживаемая ядром.</summary>
    public const int Version = 1;

    /// <summary>Шаблон допустимого идентификатора модуля: <c>[a-z][a-z0-9-]*</c>.</summary>
    public const string IdPattern = "^[a-z][a-z0-9-]*$";
}

/// <summary>
/// Контракт модуля, который хост загружает из каталога модулей.
/// </summary>
/// <remarks>
/// <para>
/// Модуль — отдельная сборка, которая ссылается на контракты ядра
/// (<c>Kouki.Shimi</c>, <c>Kouki.Mugura</c>, <c>Kouki.Kagedama.Contracts</c>) и не меняет
/// <c>Kouki.slnx</c>. Хост читает <c>module.json</c>, грузит сборку модуля в отдельный
/// <c>AssemblyLoadContext</c> и вызывает <see cref="ConfigureServices"/>.
/// </para>
/// <para>
/// Регистрация сервисов обязана быть идемпотентной: внутри <see cref="ConfigureServices"/>
/// используйте <c>TryAdd*</c>.
/// </para>
/// </remarks>
public interface IKoukiModule
{
    /// <summary>Идентификатор модуля: латиница, <c>[a-z][a-z0-9-]*</c> (например, <c>obsidian</c>).</summary>
    string Id { get; }

    /// <summary>Версия модуля.</summary>
    Version Version { get; }

    /// <summary>Версия контракта модуля; хост принимает только <see cref="KoukiModuleContract.Version"/>.</summary>
    int ApiVersion { get; }

    /// <summary>Сборки модуля с хендлерами команд — хост передаёт их в <c>AddMugura</c>.</summary>
    IReadOnlyCollection<Assembly> CommandAssemblies { get; }

    /// <summary>
    /// MCP-инструменты модуля (для <c>tools/list</c>). По умолчанию модуль не публикует
    /// инструментов; дескриптор требуется даже для команд с поверхностью
    /// <see cref="CommandSurfaces.Mcp"/>.
    /// </summary>
    IReadOnlyCollection<ModuleToolDescriptor> McpTools => Array.Empty<ModuleToolDescriptor>();

    /// <summary>
    /// Регистрирует сервисы модуля в общем DI-контейнере хоста.
    /// </summary>
    /// <param name="services">Коллекция сервисов хоста.</param>
    void ConfigureServices(IServiceCollection services);
}
