using System.Text.Json.Nodes;
using Kouki.Kagedama.Api.Api;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Xunit;

namespace Kouki.Tests.Api;

/// <summary>
/// Хостовые хуки T144 П4: <c>system.health</c> и <c>modules.info</c> объявлены ядром,
/// не модулем, и отдаются Api-хостом.
/// </summary>
public sealed class HostHooksTests
{
    private static HookRegistry Build(ModulesReport report, TimeProvider? time = null)
        => new(
            report,
            new IHookProvider[]
            {
                new SystemHealthHookProvider(report, time ?? TimeProvider.System),
                new ModulesInfoHookProvider(report, time ?? TimeProvider.System),
            },
            time ?? TimeProvider.System,
            HostHooks.Descriptors);

    [Fact]
    public void Host_hooks_are_declared_by_the_kernel()
    {
        var registry = Build(new ModulesReport(Array.Empty<ModuleInfo>()));

        Assert.Contains(registry.Descriptors, descriptor => descriptor.Name == HostHooks.SystemHealth);
        Assert.Contains(registry.Descriptors, descriptor => descriptor.Name == HostHooks.ModulesInfo);
        Assert.All(registry.Descriptors, descriptor => Assert.Equal(HookMode.Snapshot, descriptor.Mode));
        Assert.All(registry.Descriptors, descriptor => Assert.Equal(HookAuth.Host, descriptor.Auth));
    }

    [Fact]
    public async Task System_health_reports_ok_without_modules()
    {
        var registry = Build(new ModulesReport(Array.Empty<ModuleInfo>()));

        HookEnvelope envelope = await registry.ReadAsync(
            HostHooks.SystemHealth,
            HookCallers.Host,
            new HookQuery(),
            CancellationToken.None);

        Assert.Equal("ok", envelope.Data["status"]!.GetValue<string>());
        Assert.Equal(0, envelope.Data["modules"]!["total"]!.GetValue<int>());
        Assert.NotNull(envelope.Seq);
    }

    [Fact]
    public async Task Modules_info_lists_loaded_and_failed_modules()
    {
        var report = new ModulesReport(new[]
        {
            new ModuleInfo("fake-a", new Version(1, 0, 0), ModuleLoadStatus.Loaded, null, null, null, null),
            new ModuleInfo("fake-b", new Version(1, 0, 0), ModuleLoadStatus.Failed, "duplicate_command:x", null, null, null),
        });
        var registry = Build(report);

        HookEnvelope envelope = await registry.ReadAsync(
            HostHooks.ModulesInfo,
            HookCallers.Host,
            new HookQuery(),
            CancellationToken.None);

        Assert.Equal(2, envelope.Data["count"]!.GetValue<int>());
        Assert.Equal(1, envelope.Data["loaded"]!.GetValue<int>());
        Assert.Equal(1, envelope.Data["failed"]!.GetValue<int>());
        var modules = envelope.Data["modules"]!.AsArray();
        Assert.Equal("failed", modules[1]!["status"]!.GetValue<string>());
        Assert.Equal("duplicate_command:x", modules[1]!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task System_health_rejects_foreign_reader()
    {
        var registry = Build(new ModulesReport(Array.Empty<ModuleInfo>()));

        await Assert.ThrowsAsync<HookException>(async () =>
            await registry.ReadAsync(
                HostHooks.SystemHealth,
                HookCallers.Module("dashboard"),
                new HookQuery(),
                CancellationToken.None));
    }
}
