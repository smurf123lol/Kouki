using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost;

/// <summary>Поверхности команд: объявление в коде, сужение манифестом и политика доступа.</summary>
public class CommandSurfaceTests : PluginHostTestBase
{
    [Fact]
    public void Surfaces_default_to_internal_and_attribute_overrides()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        var moduleAssembly = Assert.Single(report.Find("fake-a")!.Module!.CommandAssemblies);
        IReadOnlyList<CommandSurfaceInfo> commands = CommandSurfaceCatalog.Describe(moduleAssembly);

        CommandSurfaceInfo publicCommand = Assert.Single(commands, command => command.CommandName == "fixture_public");
        Assert.Equal(CommandSurfaces.Public | CommandSurfaces.Api, publicCommand.Surfaces);

        CommandSurfaceInfo internalCommand = Assert.Single(commands, command => command.CommandName == "fixture_internal");
        Assert.Equal(CommandSurfaces.Internal, internalCommand.Surfaces);

        CommandSurfaceInfo mcpCommand = Assert.Single(commands, command => command.CommandName == "fixture_mcp");
        Assert.Equal(CommandSurfaces.Mcp, mcpCommand.Surfaces);

        // Команда без атрибута читается как Internal — fail-closed значение по умолчанию.
        Assert.Equal(CommandSurfaces.Internal, CommandSurfaceCatalog.GetSurfaces(internalCommand.HandlerType));
    }

    [Fact]
    public void Manifest_surfaces_narrow_declared_surfaces()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType,
            manifest => manifest["surfaces"] = new[] { "api" });

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Loaded, module.Status);
        Assert.Equal(CommandSurfaces.Api, module.Surfaces);

        // Объявленные Public|Api сужаются до Api: Public из манифеста не расширяет.
        Assert.Equal(
            CommandSurfaces.Api,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Public | CommandSurfaces.Api, module.Surfaces));

        // Объявленный Mcp манифестом "api" отключается вовсе.
        Assert.Equal(
            CommandSurfaces.Internal,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Mcp, module.Surfaces));

        // Манифест не расширяет объявленное: Internal остаётся Internal.
        Assert.Equal(
            CommandSurfaces.Internal,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Internal, module.Surfaces));
    }

    [Fact]
    public void Manifest_surfaces_can_narrow_to_mcp_and_never_expand()
    {
        Assert.Equal(
            CommandSurfaces.Mcp,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Api | CommandSurfaces.Mcp, CommandSurfaces.Mcp));

        // Манифест с mcp не делает Internal-команду публикуемой.
        Assert.Equal(
            CommandSurfaces.Internal,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Internal, CommandSurfaces.Mcp));

        // Без ограничения Effective возвращает объявленное как есть.
        Assert.Equal(
            CommandSurfaces.Public,
            ModuleSurfacePolicy.Effective(CommandSurfaces.Public, null));
    }

    [Fact]
    public void Default_access_policy_allows_public_and_blocks_internal()
    {
        ICommandAccessPolicy policy = new DefaultCommandAccessPolicy();

        // Владелец вызывает свои команды в любом случае.
        Assert.True(policy.IsCallable(CommandSurfaces.Internal, "fake-a", "fake-a"));
        Assert.True(policy.IsCallable(CommandSurfaces.Public, "fake-a", "fake-a"));

        // Public — можно из чужого модуля, Internal — нельзя.
        Assert.True(policy.IsCallable(CommandSurfaces.Public, "fake-b", "fake-a"));
        Assert.False(policy.IsCallable(CommandSurfaces.Internal, "fake-b", "fake-a"));

        // Api/Mcp сами по себе вызов из чужого модуля не разрешают.
        Assert.False(policy.IsCallable(CommandSurfaces.Api, "fake-b", "fake-a"));
        Assert.False(policy.IsCallable(CommandSurfaces.Mcp, "fake-b", "fake-a"));
        Assert.False(policy.IsCallable(CommandSurfaces.Api | CommandSurfaces.Mcp, "fake-b", "fake-a"));

        // Public вместе с Api считается публичной поверхностью.
        Assert.True(policy.IsCallable(CommandSurfaces.Public | CommandSurfaces.Api, "fake-b", "fake-a"));
    }

    [Fact]
    public void Access_policy_requires_caller_and_owner_ids()
    {
        ICommandAccessPolicy policy = new DefaultCommandAccessPolicy();

        Assert.Throws<ArgumentException>(() => policy.IsCallable(CommandSurfaces.Public, " ", "fake-a"));
        Assert.Throws<ArgumentException>(() => policy.IsCallable(CommandSurfaces.Public, "fake-b", ""));
    }

    [Fact]
    public void Empty_manifest_surfaces_hide_all_declared_surfaces()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType,
            manifest => manifest["surfaces"] = Array.Empty<string>());

        ModulesReport report = LoadModules(services, root);

        ModuleInfo info = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Loaded, info.Status);
        Assert.Equal(CommandSurfaces.Internal, info.Surfaces);

        var moduleAssembly = Assert.Single(info.Module!.CommandAssemblies);
        CommandSurfaceInfo publicCommand = Assert.Single(
            CommandSurfaceCatalog.Describe(moduleAssembly), command => command.CommandName == "fixture_public");
        // "surfaces": [] — валидное fail-closed: манифест сужает объявленные поверхности до пустых.
        Assert.Equal(CommandSurfaces.Internal, ModuleSurfacePolicy.Effective(publicCommand.Surfaces, info.Surfaces));
    }
}
