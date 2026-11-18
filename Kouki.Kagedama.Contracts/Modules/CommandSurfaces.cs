namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Поверхности, на которых команда модуля доступна снаружи.
/// </summary>
/// <remarks>
/// Значение по умолчанию — <see cref="Internal"/>: команда зарегистрирована в реестре,
/// но не публикуется ни в HTTP-фасаде, ни в MCP и не вызывается из чужого модуля.
/// Флаги комбинируются: одна команда может быть одновременно <see cref="Public"/>
/// и <see cref="Api"/>.
/// </remarks>
[Flags]
public enum CommandSurfaces
{
    /// <summary>
    /// Только внутри своего модуля: команда исполняется владельцем, наружу не торчит.
    /// </summary>
    Internal = 0,

    /// <summary>
    /// Другие модули могут вызывать команду через <c>IRouter</c> (часть межмодульного контракта).
    /// </summary>
    Public = 1 << 0,

    /// <summary>
    /// Разрешена через generic HTTP-фасад <c>POST /api/command</c>.
    /// </summary>
    Api = 1 << 1,

    /// <summary>
    /// Публикуется в MCP <c>tools/list</c> — только вместе с дескриптором
    /// <see cref="ModuleToolDescriptor"/> от модуля.
    /// </summary>
    Mcp = 1 << 2,
}
