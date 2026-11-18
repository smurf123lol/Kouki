using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.LifecycleTimeout;

/// <summary>Модуль, чей StartAsync висит до отмены: должен уйти в failed по таймауту.</summary>
public sealed class TimeoutLifecycleModule : IKoukiModule
{
    public string Id => "lifecycle-timeout";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
        => services.AddSingleton<IModuleLifecycle, HangingLifecycle>();

    private sealed class HangingLifecycle : IModuleLifecycle
    {
        public async Task StartAsync(CancellationToken cancellationToken)
            => await Task.Delay(Timeout.Infinite, cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
