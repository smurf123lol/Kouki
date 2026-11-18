namespace Kouki.Mugura.Dispatcher;

/// <summary>
/// Амбиентный признак того, кто вызывает команду: хост (<c>host</c>) или модуль (его id).
/// </summary>
/// <remarks>
/// <para>
/// Вызов команды может идти из хоста (HTTP-фасад, MCP, бот) или из обработчика другой
/// команды, принадлежащего модулю. Второй случай важен для политики доступа: пока
/// исполняется хендлер модуля <c>X</c>, вложенные вызовы <see cref="IRouter"/> из этого
/// хендлера считаются вызовами модуля <c>X</c>, а не хоста.
/// </para>
/// <para>
/// Значение хранится в <see cref="AsyncLocal{T}"/>, поэтому не «протекает» между
/// параллельными вызовами. Хост ничего явно не выставляет: без scope вызывающий —
/// <see cref="DefaultCaller"/>.
/// </para>
/// </remarks>
public static class CommandCallScope
{
    /// <summary>Вызывающий по умолчанию: сам хост.</summary>
    public const string DefaultCaller = "host";

    private static readonly AsyncLocal<string?> CurrentValue = new();

    /// <summary>Текущий вызывающий модуль; <c>null</c> — вызов идёт от хоста.</summary>
    public static string? Current => CurrentValue.Value;

    /// <summary>Текущий вызывающий: id модуля или <see cref="DefaultCaller"/>.</summary>
    public static string CurrentCaller => CurrentValue.Value ?? DefaultCaller;

    /// <summary>
    /// Помечает вызовы внутри <paramref name="callerModuleId"/> как вызовы этого модуля.
    /// </summary>
    /// <param name="callerModuleId">id модуля-вызывающего (не пустой).</param>
    /// <returns>Область, при освобождении восстанавливающая прежнего вызывающего.</returns>
    public static IDisposable Push(string callerModuleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerModuleId);

        string? previous = CurrentValue.Value;
        CurrentValue.Value = callerModuleId;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentValue.Value = previous;
        }
    }
}
