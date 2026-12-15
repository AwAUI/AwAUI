using System;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public sealed class ReplayTests
{
    [Fact]
    public void Budget_is_inclusive_but_rejects_incomplete_or_slower_runs()
    {
        var b = new DebugCommand.Budget(P95Ms: 12, MaxMs: 20, DroppedFrames: 1, MinFrames: 20, TolerancePercent: 10);
        Assert.Empty(DebugCommand.EvaluateBudget(b, 20, false, 11, 20, 1, 10));
        Assert.Single(DebugCommand.EvaluateBudget(b, 20, false, 11.1, 20, 1, 10));
        Assert.NotEmpty(DebugCommand.EvaluateBudget(b, 19, false, 1, 1, 0, null));
        Assert.NotEmpty(DebugCommand.EvaluateBudget(b, 2048, true, 1, 1, 0, null));
        Assert.Equal(3, DebugCommand.EvaluateBudget(b, 30, false, 13, 21, 2, null).Count);
    }

    [Theory]
    [InlineData("""{"steps":[{"op":"click","target":"#x"},{"op":"scroll","target":"#x","deltaY":0}]}""")]
    [InlineData("""{"steps":[{"op":"click","target":"#x"}],"budget":{"p59Ms":8}}""")]
    [InlineData("""{"steps":[{"op":"pause","ms":15000}]}""")]
    [InlineData("""{"steps":[{"op":"type","text":"no target"}]}""")]
    public void Entire_plan_is_validated_before_replay(string plan) =>
        Assert.Throws<ArgumentException>(() => DebugCommand.ReadPlan(plan));
}
