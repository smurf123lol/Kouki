using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.LifecycleThrowing;

/// <summary>Модуль, чей StartAsync бросает исключение: должен уйти в failed, хост выжить.</summary>
public sealed class ThrowingLifecycleModule : IKoukiModule
{
    public string Id => "lifecycle-throw";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
        => services.AddSingleton<IModuleLifecycle, ThrowingLifecycle>();

    private sealed class ThrowingLifecycle : IModuleLifecycle
    {
        public Task StartAsync(CancellationToken cancellationToken)
            => throw new InvalidOperationException("жизненный цикл сломан");

        public Task StopAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}

/// <summary>Соседний модуль без жизненного цикла: должен остаться loaded.</summary>
public sealed class NeighborLifecycleModule : IKoukiModule
{
    public string Id => "lifecycle-neighbor";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
    {
    }
}
