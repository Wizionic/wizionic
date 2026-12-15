namespace App.Core.Tools;

/// <summary>Result of applying a tool result to the turn's character budget.</summary>
public readonly record struct ToolResultBudgetOutcome(string Text, bool Truncated, int CharsUsed);

/// <summary>
/// Bounds how much tool-result text one turn may add to the conversation. Tool results
/// accumulate across the function-invocation loop after the context trim has already run,
/// so a few large results can push a small-window model past its context.
/// </summary>
public static class ToolResultBudget
{
    public const int MinChars = 4_000;
    public const int MaxChars = 60_000;

    public const string TruncatedSuffix =
        "\n… (truncated: this turn's tool-result budget is used up — answer with what you have)";

    public const string ExhaustedText =
        "(tool-result budget for this turn reached — answer with what you have, or start a new turn)";

    public static int ForContext(int contextLimit) =>
        Math.Clamp(contextLimit, MinChars, MaxChars);

    /// <param name="text">Raw tool result text.</param>
    /// <param name="budget">Total characters allowed for tool results this turn.</param>
    /// <param name="used">Characters already consumed this turn.</param>
    public static ToolResultBudgetOutcome Apply(string? text, int budget, int used)
    {
        text ??= "";
        var remaining = Math.Max(budget - used, 0);
        if (text.Length <= remaining)
            return new ToolResultBudgetOutcome(text, false, used + text.Length);

        if (remaining > 0)
            return new ToolResultBudgetOutcome(text[..remaining] + TruncatedSuffix, true, budget);

        return new ToolResultBudgetOutcome(ExhaustedText, true, budget);
    }
}
