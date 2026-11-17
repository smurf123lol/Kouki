namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Отсев шумовых «транскриптов» распознавания.
/// </summary>
/// <remarks>
/// Whisper на фоне (телевизор, чужая речь, шум) пишет пометки в звёздочках или
/// скобках: «*звук от воды*», «(звук пива)», «[музыка]». Это не фраза человека —
/// задача и ответ на такую строку не создаются. Фраза целиком в звёздочки не
/// оборачивается, поэтому правило узкое: только короткая строка, начинающаяся со
/// скобки/звёздочки, либо полностью обёрнутая в звёздочки.
/// </remarks>
public static class NoiseTranscript
{
    private const int MaxMarkerLength = 80;

    /// <summary>
    /// Определяет, является ли распознанная строка пометкой не речи.
    /// </summary>
    /// <param name="transcript">Текст от распознавания.</param>
    /// <returns><c>true</c>, если это шумовая пометка, а не фраза человека.</returns>
    public static bool IsNoise(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return false;
        }

        string text = transcript.Trim();
        if (text.Length < 3 || text.Length > MaxMarkerLength)
        {
            return false;
        }

        char first = text[0];
        bool opensMarker = first is '*' or '(' or '[' or '{';
        if (!opensMarker)
        {
            return false;
        }

        // Скобка закрыта или текст целиком в звёздочках — шумовая пометка.
        return first == '[' || first == '(' || first == '{' || text[^1] == '*';
    }
}
