using Kouki.Kagedama.Contracts;

namespace Kouki.Tasks;

/// <summary>
/// Приём фраз в объёме контракта: полный результат остаётся внутри модуля задач.
/// </summary>
public sealed class TaskIntakeAdapter(TaskIntakeService intake) : ITaskIntake
{
    /// <inheritdoc />
    public async Task<IntakeOutcome> IntakeAsync(
        string text,
        string source,
        CancellationToken cancellationToken = default,
        double? asrConfidence = null,
        string? audioPath = null,
        string? intentHint = null,
        IReadOnlyList<string>? tags = null,
        bool continueDialogue = false)
    {
        IntakeResult result = await intake.IntakeAsync(
            text,
            source,
            cancellationToken,
            asrConfidence,
            audioPath,
            intentHint,
            tags,
            continueDialogue).ConfigureAwait(false);

        return ToOutcome(result);
    }

    /// <summary>
    /// Полный результат модуля → результат в объёме контракта: хостам нужен только он.
    /// </summary>
    /// <param name="result">Результат приёма модуля задач.</param>
    /// <returns>Результат в объёме <see cref="IntakeOutcome"/>.</returns>
    public static IntakeOutcome ToOutcome(IntakeResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new IntakeOutcome(
            result.Task,
            new IntakeRouteView(
                new IntakeIntentSummary(
                    result.Route.Intent.Intent,
                    result.Route.Intent.Score,
                    result.Route.Intent.Model,
                    result.Route.Intent.JournalId),
                result.Route.CommandName,
                result.Route.Result,
                result.Route.Executed,
                result.Route.Error),
            result.AutoExecuted,
            result.Outcome,
            result.ActionId)
        {
            Tags = result.Tags,
        };
    }
}
