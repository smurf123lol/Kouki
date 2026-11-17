namespace Kouki.Questions;

/// <summary>
/// Настройки модуля вопросов: хранение аудио и каталог записей.
/// </summary>
public sealed record QuestionsModuleOptions
{
    /// <summary>
    /// Сохранять ли аудио голосовых фраз (<c>Kouki:StoreAudio</c>).
    /// </summary>
    public bool StoreAudio { get; init; } = true;

    /// <summary>
    /// Каталог, куда сохраняются записи (<c>Kouki:AudioDirectory</c>).
    /// </summary>
    public string AudioDirectory { get; init; } = "audio";
}
