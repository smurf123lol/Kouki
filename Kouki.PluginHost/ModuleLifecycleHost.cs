using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kouki.PluginHost;

/// <summary>
/// Оркестратор жизненного цикла модулей (T146): старт в порядке загрузки,
/// остановка в обратном порядке, таймаут на каждый шаг.
/// </summary>
/// <remarks>
/// <para>
/// Вызывается хостом после <see cref="PluginLoader.Load"/>/<see cref="PluginLoader.ApplyServices"/>
/// и до публикации эндпоинтов/команд/хуков/MCP-инструментов модулей: упавший или
/// зависший на старте модуль помечается <see cref="ModuleLoadStatus.Failed"/> и в
/// отчёт попадает причина <c>lifecycle_start: ...</c>; остальные модули продолжают
/// стартовать. Состояния <see cref="ModuleLifecycleState"/> пишутся в живой
/// <see cref="ModulesReport"/> и видны в health и хуке <c>modules.info</c>.
/// </para>
/// <para>
/// Реализации <see cref="IModuleLifecycle"/> берутся с entry-класса модуля и/или
/// из DI по ключу = id модуля (загрузчик переносит их keyed). Модуль без
/// реализации не требует действий: после старта он считается
/// <see cref="ModuleLifecycleState.Running"/>, при остановке — <see cref="ModuleLifecycleState.Stopped"/>.
/// </para>
/// </remarks>
public sealed class ModuleLifecycleHost
{
    /// <summary>Таймаут шага жизненного цикла по умолчанию, если хост не задал свой.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly ModulesReport _report;
    private readonly IServiceProvider _services;
    private readonly TimeSpan _timeout;
    private readonly ILogger<ModuleLifecycleHost>? _logger;
    private readonly List<string> _started = [];
    private readonly List<StartedLifecycle> _running = [];

    /// <summary>
    /// Создаёт оркестратор.
    /// </summary>
    /// <param name="report">Живой отчёт модулей: сюда пишется статус failed и состояние lifecycle.</param>
    /// <param name="services">Провайдер хоста с keyed-регистрациями модулей.</param>
    /// <param name="timeout">Таймаут одного шага; <c>null</c> — <see cref="DefaultTimeout"/>.</param>
    /// <param name="logger">Логгер; ошибки остановки не пробрасываются, а логируются.</param>
    public ModuleLifecycleHost(
        ModulesReport report,
        IServiceProvider services,
        TimeSpan? timeout = null,
        ILogger<ModuleLifecycleHost>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(services);

        _report = report;
        _services = services;
        _timeout = timeout ?? DefaultTimeout;
        _logger = logger;

        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout), _timeout, "Таймаут жизненного цикла модуля должен быть больше нуля.");
        }
    }

    /// <summary>Таймаут одного шага старта/остановки.</summary>
    public TimeSpan Timeout => _timeout;

    /// <summary>id модулей, чей жизненный цикл успешно стартовал (в порядке старта).</summary>
    public IReadOnlyList<string> StartedModuleIds => _started;

    /// <summary>
    /// Стартует все загруженные модули последовательно в порядке отчёта.
    /// </summary>
    /// <param name="cancellationToken">Отмена хоста: прерывает старт и пробрасывается.</param>
    public async Task StartAllAsync(CancellationToken cancellationToken = default)
    {
        _started.Clear();
        _running.Clear();

        ModuleInfo[] modules = _report.LoadedModules.ToArray();
        foreach (ModuleInfo info in modules)
        {
            IReadOnlyList<IModuleLifecycle> lifecycles = ResolveLifecycles(info);
            if (lifecycles.Count == 0)
            {
                // Модулю нечего запускать: по контракту он считается работающим сразу.
                _report.SetLifecycle(info.Id, ModuleLifecycleState.Running);
                _started.Add(info.Id);
                continue;
            }

            _report.SetLifecycle(info.Id, ModuleLifecycleState.Starting);

            int startedCount = 0;
            bool failed = false;
            foreach (IModuleLifecycle lifecycle in lifecycles)
            {
                try
                {
                    await StartOneAsync(info.Id, lifecycle, cancellationToken).ConfigureAwait(false);
                    startedCount++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _report.SetLifecycle(info.Id, ModuleLifecycleState.Pending);
                    throw;
                }
                catch (Exception exception)
                {
                    string reason = exception is TimeoutException
                        ? $"таймаут старта {_timeout.TotalSeconds:0.##} с"
                        : exception.Message;
                    string error = $"lifecycle_start: {lifecycle.GetType().FullName}: {reason}";
                    _logger?.LogError(
                        "Модуль {Id} не стартовал: {Error}", info.Id, error);
                    _report.MarkFailed(info.Id, error);

                    // Уже стартовавшие реализации этого модуля гасим, чтобы
                    // остановка хоста не трогала полузапущенное состояние.
                    for (int index = startedCount - 1; index >= 0; index--)
                    {
                        await SafeStopAsync(info.Id, lifecycles[index], cancellationToken)
                            .ConfigureAwait(false);
                        startedCount--;
                    }

                    failed = true;
                    break;
                }
            }

            if (failed)
            {
                continue;
            }

            _report.SetLifecycle(info.Id, ModuleLifecycleState.Running);

            for (int index = 0; index < startedCount; index++)
            {
                _running.Add(new StartedLifecycle(info.Id, lifecycles[index]));
            }

            _started.Add(info.Id);
        }
    }

    /// <summary>
    /// Останавливает запущенные жизненные циклы в обратном порядке старта.
    /// Ошибки логируются и не прерывают остановку остальных модулей.
    /// </summary>
    /// <param name="cancellationToken">Отмена хоста.</param>
    /// <remarks>
    /// Токен хоста может быть уже отменён (например, остановка по Ctrl+C пришла раньше,
    /// чем начался <see cref="StopAllAsync"/>): гашение всё равно выполняется — с
    /// независимым токеном и тем же таймаутом на шаг (N4 ревью T146 П1). Иначе
    /// модули оставались бы неостановленными, а их ресурсы — занятыми.
    /// </remarks>
    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        CancellationToken effectiveToken = cancellationToken.IsCancellationRequested
            ? CancellationToken.None
            : cancellationToken;

        string[] order = [.. _started];
        for (int index = order.Length - 1; index >= 0; index--)
        {
            string moduleId = order[index];
            ModuleLifecycleState current = _report.LifecycleOf(moduleId);
            if (current is ModuleLifecycleState.Failed or ModuleLifecycleState.Stopped)
            {
                continue;
            }

            _report.SetLifecycle(moduleId, ModuleLifecycleState.Stopping);

            for (int lifecycleIndex = _running.Count - 1; lifecycleIndex >= 0; lifecycleIndex--)
            {
                StartedLifecycle entry = _running[lifecycleIndex];
                if (!string.Equals(entry.ModuleId, moduleId, StringComparison.Ordinal))
                {
                    continue;
                }

                await SafeStopAsync(entry.ModuleId, entry.Lifecycle, effectiveToken)
                    .ConfigureAwait(false);
            }

            _report.SetLifecycle(moduleId, ModuleLifecycleState.Stopped);
        }

        _running.Clear();
        _started.Clear();
    }

    private async Task StartOneAsync(
        string moduleId,
        IModuleLifecycle lifecycle,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_timeout);

        try
        {
            await lifecycle.StartAsync(timeoutSource.Token)
                .WaitAsync(_timeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            // Модуль заметил отмену собственного токена раньше, чем WaitAsync
            // успел бросить TimeoutException: для вызывающего это тот же таймаут.
            throw new TimeoutException();
        }
        catch (TimeoutException exception)
        {
            _logger?.LogWarning(
                "Модуль {Id}: старт не уложился в таймаут {Timeout}", moduleId, _timeout);
            throw new TimeoutException(exception.Message, exception);
        }
    }

    private async Task SafeStopAsync(
        string moduleId,
        IModuleLifecycle lifecycle,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_timeout);

        try
        {
            await lifecycle.StopAsync(timeoutSource.Token)
                .WaitAsync(_timeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                "Модуль {Id}: остановка жизненного цикла не удалась: {Error}",
                moduleId,
                $"lifecycle_stop: {lifecycle.GetType().FullName}: {exception.Message}");
        }
    }

    private IReadOnlyList<IModuleLifecycle> ResolveLifecycles(ModuleInfo info)
    {
        if (info.Module is IModuleLifecycle direct)
        {
            return [direct];
        }

        IModuleLifecycle[] keyed =
            _services.GetKeyedServices<IModuleLifecycle>(info.Id).ToArray();
        return keyed.Length > 0 ? keyed : [];
    }

    private sealed record StartedLifecycle(string ModuleId, IModuleLifecycle Lifecycle);
}
