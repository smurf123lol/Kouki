using Kouki.PluginHost;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Политика общих сборок загрузчика модулей.
/// </summary>
/// <remarks>
/// Регрессия T142 П2: <c>Kouki.Yasabi</c> и <c>Kouki.Kagedama.Transport</c>
/// не были в списке общих. Модуль, опубликованный со своей копией такой сборки, получал
/// другой тип (<c>IClassifierCatalog</c> из приватной Yasabi), DI хоста его не находил,
/// и все запросы API падали на «Failure to infer one or more parameters».
/// </remarks>
public class SharedAssemblyPolicyTests
{
    [Theory]
    // Контракты ядра, о которых модули договариваются с хостом.
    [InlineData("Kouki.Shimi")]
    [InlineData("Kouki.Mugura")]
    [InlineData("Kouki.Kagedama.Contracts")]
    [InlineData("Kouki.PluginHost")]
    // Ядровые библиотеки, типы которых модули принимают в DI и эндпоинтах (T142 П2).
    [InlineData("Kouki.Yasabi")]
    [InlineData("Kouki.Kagedama.Transport")]
    // Остальные сборки ядра, типы которых модули получают из DI (T144 П2, §2.6.3):
    // приватная копия даёт свой SqliteSession/интерфейсы ответчика и ломает резолвинг.
    [InlineData("Kouki.Kagedama.Data")]
    [InlineData("Kouki.Kotae")]
    [InlineData("Kouki.Kagedama")]
    [InlineData("Kouki.Adapters.Console")]
    // Платформа.
    [InlineData("System.Runtime")]
    [InlineData("Microsoft.Extensions.DependencyInjection.Abstractions")]
    [InlineData("Microsoft.AspNetCore.Http.Abstractions")]
    [InlineData("netstandard")]
    public void Core_and_platform_assemblies_are_shared(string name)
    {
        Assert.True(SharedAssemblyPolicy.IsShared(name), $"{name} должна резолвиться из основного контекста.");
    }

    [Theory]
    [InlineData("Kouki.Tasks")]
    [InlineData("Kouki.Reminders")]
    [InlineData("Kouki.Questions")]
    [InlineData("Kouki.Journal")]
    [InlineData("Kouki.Dashboard")]
    [InlineData("Kouki.Module.Obsidian")]
    // T149: слух уехал в модуль `un` — его сборка не общая, у неё свой контекст загрузки.
    [InlineData("Kouki.Un")]
    [InlineData("Kouki.Kagedama.Api")]
    [InlineData("SomeModule.Dependency")]
    public void Module_assemblies_are_not_shared(string name)
    {
        Assert.False(SharedAssemblyPolicy.IsShared(name), $"{name} — сборка модуля, у неё свой контекст загрузки.");
    }

    [Fact]
    public void Empty_name_is_shared()
    {
        Assert.True(SharedAssemblyPolicy.IsShared(null));
        Assert.True(SharedAssemblyPolicy.IsShared(" "));
    }
}
