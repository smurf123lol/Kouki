using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Handlers;

namespace Kouki.PluginHost;

/// <summary>Поверхности одной команды модуля.</summary>
/// <param name="CommandName">Имя команды из <see cref="CommandAttribute"/>.</param>
/// <param name="HandlerType">Тип хендлера.</param>
/// <param name="Surfaces">Объявленные поверхности; без атрибута — <see cref="CommandSurfaces.Internal"/>.</param>
public sealed record CommandSurfaceInfo(string CommandName, Type HandlerType, CommandSurfaces Surfaces);

/// <summary>
/// Читает объявления поверхностей команд из сборок модулей.
/// </summary>
/// <remarks>
/// Ядро само по себе не публикует команды по поверхностям: оно лишь описывает,
/// что модуль объявил. Фильтрацию фасадов (HTTP/MCP/межмодульные вызовы) выполняет хост,
/// чтобы правила безопасности жили в одном месте.
/// </remarks>
public static class CommandSurfaceCatalog
{
    /// <summary>
    /// Возвращает поверхности хендлера: атрибут <see cref="CommandSurfaceAttribute"/>
    /// или <see cref="CommandSurfaces.Internal"/>, если атрибута нет.
    /// </summary>
    /// <param name="handlerType">Тип хендлера команды.</param>
    /// <returns>Флаги поверхностей.</returns>
    public static CommandSurfaces GetSurfaces(Type handlerType)
    {
        ArgumentNullException.ThrowIfNull(handlerType);
        return handlerType.GetCustomAttribute<CommandSurfaceAttribute>()?.Surfaces ?? CommandSurfaces.Internal;
    }

    /// <summary>Описывает все команды сборки.</summary>
    /// <param name="assembly">Сборка модуля.</param>
    /// <returns>Записи по командам в порядке обхода типов.</returns>
    public static IReadOnlyList<CommandSurfaceInfo> Describe(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        List<CommandSurfaceInfo> result = new();
        foreach (Type type in GetLoadableTypes(assembly))
        {
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition)
            {
                continue;
            }

            CommandAttribute? command = type.GetCustomAttribute<CommandAttribute>();
            if (command is null || string.IsNullOrWhiteSpace(command.Name))
            {
                continue;
            }

            bool hasHandler = type.GetInterfaces().Any(iface =>
                iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(ICommandHandler<>));
            if (!hasHandler)
            {
                continue;
            }

            result.Add(new CommandSurfaceInfo(command.Name, type, GetSurfaces(type)));
        }

        return result;
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null)!;
        }
    }
}
