namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Запись одного хода диалога: вопрос пользователя и ответ модели.
/// </summary>
/// <remarks>
/// Ход нужен двум местам: команде <c>ask</c>, которая помнит предыдущий обмен,
/// и приёму фразы, который по фразе «запиши это» достаёт последний ответ.
/// Поэтому запись живёт в контрактах, а не в модуле: иначе модули ссылались бы друг на друга.
/// </remarks>
/// <param name="Question">Вопрос пользователя.</param>
/// <param name="Answer">Ответ модели.</param>
/// <param name="At">Время ответа (UTC).</param>
public sealed record LastDialogueTurn(string Question, string Answer, DateTimeOffset At)
{
    /// <summary>Срок годности памяти предыдущего хода диалога.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
}
