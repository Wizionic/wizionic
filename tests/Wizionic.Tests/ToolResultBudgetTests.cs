using App.Core.Tools;

namespace Wizionic.Tests;

/// <summary>
/// The per-turn tool-result budget: proportional to the context window, truncates what does
/// not fit, and tells the model to answer once it is spent.
/// </summary>
public class ToolResultBudgetTests
{
    [Theory]
    [InlineData(1024, 4000)]
    [InlineData(8192, 8192)]
    [InlineData(32768, 32768)]
    [InlineData(1_048_576, 60000)]
    public void Budget_is_clamped_between_floor_and_cap(int contextLimit, int expected) =>
        Assert.Equal(expected, ToolResultBudget.ForContext(contextLimit));

    [Fact]
    public void Result_that_fits_is_untouched()
    {
        var outcome = ToolResultBudget.Apply("hello", budget: 100, used: 10);

        Assert.Equal("hello", outcome.Text);
        Assert.False(outcome.Truncated);
        Assert.Equal(15, outcome.CharsUsed);
    }

    [Fact]
    public void Result_over_the_remaining_budget_is_truncated()
    {
        var outcome = ToolResultBudget.Apply(new string('x', 200), budget: 100, used: 60);

        Assert.True(outcome.Truncated);
        Assert.Equal(new string('x', 40) + ToolResultBudget.TruncatedSuffix, outcome.Text);
        Assert.Equal(100, outcome.CharsUsed);
    }

    [Fact]
    public void Spent_budget_returns_the_answer_now_message()
    {
        var outcome = ToolResultBudget.Apply(new string('x', 10), budget: 100, used: 100);

        Assert.True(outcome.Truncated);
        Assert.Equal(ToolResultBudget.ExhaustedText, outcome.Text);
        Assert.Equal(100, outcome.CharsUsed);
    }

    [Fact]
    public void Null_text_is_treated_as_empty()
    {
        var outcome = ToolResultBudget.Apply(null, budget: 100, used: 5);

        Assert.Equal("", outcome.Text);
        Assert.False(outcome.Truncated);
        Assert.Equal(5, outcome.CharsUsed);
    }
}
