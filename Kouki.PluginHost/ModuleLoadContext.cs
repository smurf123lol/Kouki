using System.Reflection;
using System.Runtime.Loader;

namespace Kouki.PluginHost;

/// <summary>
/// Контекст загрузки одного модуля.
/// </summary>
/// <remarks>
/// <item>
/// Контекст не собираемый (<c>isCollectible: false</c>): .NET не умеет выгружать
/// <c>AssemblyLoadContext</c> с живого сервера без снятия приложения, поэтому
/// перезагрузка модуля «на лету» не поддерживается — только рестарт хоста.
/// </item>
/// <item>
/// Общие сборки возвращаются в основной контекст (<c>null</c> из <see cref="Load"/>).
/// Приватные зависимости модуля резолвятся через <see cref="AssemblyDependencyResolver"/>,
/// но только из каталога модуля: путь за его пределы не отдаётся.
/// </item>
/// </remarks>
internal sealed class ModuleLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _moduleDirectory;

    public ModuleLoadContext(string moduleId, string entryAssemblyPath)
        : base($"kouki-module-{moduleId}", isCollectible: false)
    {
        _resolver = new AssemblyDependencyResolver(entryAssemblyPath);
        _moduleDirectory = Path.GetDirectoryName(entryAssemblyPath) ?? string.Empty;
    }

    /// <inheritdoc />
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (SharedAssemblyPolicy.IsShared(assemblyName.Name))
        {
            return null;
        }

        string? path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromModuleDirectory(path);
    }

    /// <inheritdoc />
    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (path is null || !IsInsideModuleDirectory(path))
        {
            return IntPtr.Zero;
        }

        return LoadUnmanagedDllFromPath(path);
    }

    private Assembly? LoadFromModuleDirectory(string path)
        => IsInsideModuleDirectory(path) ? LoadFromAssemblyPath(path) : null;

    private bool IsInsideModuleDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(_moduleDirectory))
        {
            return false;
        }

        string full = Path.GetFullPath(path);
        string dir = Path.GetFullPath(_moduleDirectory);
        if (!dir.EndsWith(Path.DirectorySeparatorChar))
        {
            dir += Path.DirectorySeparatorChar;
        }

        return full.StartsWith(dir, StringComparison.Ordinal);
    }
}
