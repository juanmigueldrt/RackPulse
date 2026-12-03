using RackPulse.Core.Settings;
using Xunit;

namespace RackPulse.Tests;

public sealed class Orc254PendingChangesTrackerTests
{
    [Fact]
    public void WithoutBaseline_NeverPending() => Assert.False(new PendingChangesTracker().IsPending("a"));

    [Fact]
    public void ChangeAfterBaseline_IsPending_AndSaveClearsIt()
    {
        var tracker = new PendingChangesTracker();
        tracker.MarkSaved("a|1");
        Assert.False(tracker.IsPending("a|1"));
        Assert.True(tracker.IsPending("a|2"));
        tracker.MarkSaved("a|2");
        Assert.False(tracker.IsPending("a|2"));
        Assert.False(tracker.IsPending("a|2".ToString()));
    }

    [Fact]
    public void RevertingToBaseline_ClearsPending()
    {
        var tracker = new PendingChangesTracker();
        tracker.MarkSaved("x");
        Assert.True(tracker.IsPending("y"));
        Assert.False(tracker.IsPending("x"));
    }
}
