namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Значения по умолчанию для приёма фразы, общие для композиции хостов и модулей:
/// чтобы порог не задавался числом в двух местах.
/// </summary>
public static class IntakeDefaults
{
    /// <summary>
    /// Минимальная уверенность распознавания по умолчанию, см. <c>IntakeOptions.ConfidenceThreshold</c>.
    /// </summary>
    public const double ConfidenceThreshold = 0.75d;
}
