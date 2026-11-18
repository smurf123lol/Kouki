namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Объявляет поверхности, на которых доступна команда модуля.
/// </summary>
/// <remarks>
/// Атрибут вешается на класс-хендлер рядом с <c>[Command]</c>. Без атрибута команда
/// считается <see cref="CommandSurfaces.Internal"/> — это fail-closed значение.
/// Ядро только читает объявление; публикацию фасадов выполняет хост.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class CommandSurfaceAttribute : Attribute
{
    /// <summary>Объявленные поверхности команды.</summary>
    public CommandSurfaces Surfaces { get; }

    /// <summary>Создаёт атрибут с набором поверхностей.</summary>
    /// <param name="surfaces">Поверхности команды; <see cref="CommandSurfaces.Internal"/> — значение по умолчанию.</param>
    public CommandSurfaceAttribute(CommandSurfaces surfaces)
    {
        Surfaces = surfaces;
    }
}
