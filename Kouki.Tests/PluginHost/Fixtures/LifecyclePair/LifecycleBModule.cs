using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost.Fixtures.LifecyclePair;

/// <summary>Модуль B: entry-класс сам реализует IModuleLifecycle.</summary>
public sealed class LifecycleBModule : IKoukiModule, IModuleLifecycle
{
    public string Id => "lifecycle-b";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        LifecycleLog.Write("B.start");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        LifecycleLog.Write("B.stop");
        return Task.CompletedTask;
    }
}
