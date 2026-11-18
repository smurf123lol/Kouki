using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kouki.Tests.PluginHost.Fixtures.HostedServiceModule;

/// <summary>Модуль с IHostedService: загрузчик обязан перевести его в failed (T146).</summary>
public sealed class HostedServiceModuleFixture : IKoukiModule
{
    public string Id => "hosted-forbidden";

    public Version Version => new(1, 0, 0);

    public int ApiVersion => KoukiModuleContract.Version;

    public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies => Array.Empty<System.Reflection.Assembly>();

    public void ConfigureServices(IServiceCollection services)
        => services.AddSingleton<IHostedService, FakeHostedService>();

    private sealed class FakeHostedService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
