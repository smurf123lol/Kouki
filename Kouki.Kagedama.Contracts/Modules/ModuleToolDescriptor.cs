using System.Text.Json.Nodes;

namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Дескриптор MCP-инструмента, который публикует модуль.
/// </summary>
/// <remarks>
/// MCP-инструмент не всегда равен команде 1:1: инструмент может вызывать сервис модуля
/// напрямую. Поэтому хост берёт <c>tools/list</c> не из реестра команд, а из объявленных
/// модулем дескрипторов: имя, описание, JSON-схема аргументов, маппинг на команду
/// и признак обязательного подтверждения.
/// </remarks>
/// <param name="Name">Имя инструмента в <c>tools/list</c> (например, <c>kouki_add_task</c>).</param>
/// <param name="Description">Описание инструмента для агента.</param>
/// <param name="InputSchema">JSON-схема аргументов инструмента (тип <c>object</c>).</param>
/// <param name="Command">Команда, в которую маппится инструмент; <c>null</c>, если инструмент вызывает сервис напрямую.</param>
/// <param name="RequiresConfirmation">Нужно ли подтверждение человека перед вызовом.</param>
public sealed record ModuleToolDescriptor(
    string Name,
    string Description,
    JsonObject InputSchema,
    string? Command = null,
    bool RequiresConfirmation = false);
