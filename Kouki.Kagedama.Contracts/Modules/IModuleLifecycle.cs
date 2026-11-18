namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Жизненный цикл модуля: детерминированный старт после готовности ядра и
/// остановка до остановки хоста (T146).
/// </summary>
/// <remarks>
/// <para>
/// Реализация регистрируется модулем в <see cref="IKoukiModule.ConfigureServices"/>
/// (<c>services.AddSingleton&lt;IModuleLifecycle, ...&gt;()</c>) либо вешается на
/// сам entry-класс модуля. Загрузчик переносит реализации в DI хоста с ключом —
/// id модуля, а <c>ModuleLifecycleHost</c> вызывает их в порядке загрузки
/// (остановка — в обратном).
/// </para>
/// <para>
/// <c>Microsoft.Extensions.Hosting.IHostedService</c> в модулях запрещён
/// (загрузчик переводит такой модуль в <c>failed</c>): официальный механизм
/// ровно один — этот интерфейс.
/// </para>
/// </remarks>
public interface IModuleLifecycle
{
    /// <summary>
    /// Стартует модуль. Вызывается после готовности ядра, до обслуживания запросов
    /// и до публикации эндпоинтов/команд/хуков/MCP-инструментов модуля.
    /// </summary>
    /// <param name="cancellationToken">Токен таймаута старта (по умолчанию 30 с).</param>
    /// <returns>Задача старта модуля.</returns>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Останавливает модуль. Вызывается до остановки хоста, в обратном порядке
    /// относительно старта; ошибка остановки логируется и не роняет остальные модули.
    /// </summary>
    /// <param name="cancellationToken">Токен таймаута остановки (по умолчанию 30 с).</param>
    /// <returns>Задача остановки модуля.</returns>
    Task StopAsync(CancellationToken cancellationToken);
}
