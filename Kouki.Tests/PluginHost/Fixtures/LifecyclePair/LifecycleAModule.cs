using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.LifecyclePair;

/// <summary>Модуль A: IModuleLifecycle регистрируется через ConfigureServices (keyed в хосте).</summary>
public sealed class LifecycleAModule : IKoukiModule
{
    public string Id => "lifecycle-a";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
        => services.AddSingleton<IModuleLifecycle, LifecycleALogger>();

    private sealed class LifecycleALogger : IModuleLifecycle
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            LifecycleLog.Write("A.start");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            LifecycleLog.Write("A.stop");
            return Task.CompletedTask;
        }
    }
}
