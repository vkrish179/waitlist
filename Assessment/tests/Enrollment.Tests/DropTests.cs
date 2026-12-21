using Enrollment.Core;

namespace Enrollment.Tests;

public class DropTests
{
    [Fact]
    public async Task Drop_PromotesWaitersInFifoOrder()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");

        var first = await h.Drop("a");
        Assert.Equal(DropOutcome.Dropped, first.Outcome);
        Assert.Equal("b", first.PromotedLearnerId);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "b" }, snap.Enrolled);
        Assert.Equal(new[] { "c" }, snap.Waitlist);

        var second = await h.Drop("b");
        Assert.Equal("c", second.PromotedLearnerId);
        snap = await h.Snapshot();
        Assert.Equal(new[] { "c" }, snap.Enrolled);
        Assert.Empty(snap.Waitlist);
    }

    [Fact]
    public async Task Drop_WithEmptyWaitlist_JustFreesTheSeat()
    {
        var h = new Harness(capacity: 1).Eligible("a");
        await h.Enroll("a");

        var result = await h.Drop("a");

        Assert.Equal(DropOutcome.Dropped, result.Outcome);
        Assert.Null(result.PromotedLearnerId);
        Assert.Empty((await h.Snapshot()).Enrolled);
    }

    [Fact]
    public async Task Drop_SkipsIneligibleWaiter_ButKeepsTheirPlace()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");
        h.Ineligible("b");                       // front of the queue becomes ineligible

        var result = await h.Drop("a");

        Assert.Equal("c", result.PromotedLearnerId);   // b skipped, c promoted
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "c" }, snap.Enrolled);
        Assert.Equal(new[] { "b" }, snap.Waitlist);    // b still waiting, same spot

        h.Eligible("b");                         // b qualifies again
        var next = await h.Drop("c");
        Assert.Equal("b", next.PromotedLearnerId);
    }

    // Proves a skipped waiter keeps their place AHEAD of people who joined later. With a single waiter
    // (or when every waiter is skipped) "keeps their place" and "moved to the back" look identical.
    [Fact]
    public async Task Drop_SkippedWaiter_KeepsPriorityOverLaterWaiters()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c", "d");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");
        await h.Enroll("d");
        h.Ineligible("b");                       // b is first in line but ineligible

        var first = await h.Drop("a");

        Assert.Equal("c", first.PromotedLearnerId);    // b skipped, c is next eligible
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "c" }, snap.Enrolled);
        Assert.Equal(new[] { "b", "d" }, snap.Waitlist);   // b still ahead of d

        h.Eligible("b");                         // b qualifies again
        var second = await h.Drop("c");

        Assert.Equal("b", second.PromotedLearnerId);   // b before d: place was kept
        snap = await h.Snapshot();
        Assert.Equal(new[] { "b" }, snap.Enrolled);
        Assert.Equal(new[] { "d" }, snap.Waitlist);
    }

    [Fact]
    public async Task Drop_WhenEveryWaiterIsIneligible_SeatStaysOpen_AndNobodyIsPromoted()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");
        h.Ineligible("b", "c");
        var before = h.Events.Events.Count;

        var result = await h.Drop("a");

        Assert.Equal(DropOutcome.Dropped, result.Outcome);
        Assert.Null(result.PromotedLearnerId);
        var snap = await h.Snapshot();
        Assert.Empty(snap.Enrolled);                         // seat stays open
        Assert.Equal(new[] { "b", "c" }, snap.Waitlist);     // order untouched

        var newEvents = h.EventLog().Skip(before).ToArray();
        Assert.Equal(new[] { "LearnerDropped:a" }, newEvents);   // only Dropped
        Assert.DoesNotContain(h.Events.Events, e => e is LearnerPromoted);
    }

    [Fact]
    public async Task Drop_WhileWaitlisted_LeavesTheQueue_AndSeatHolderIsUntouched()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");

        var result = await h.Drop("b");

        Assert.Equal(DropOutcome.RemovedFromWaitlist, result.Outcome);
        Assert.Null(result.PromotedLearnerId);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "a" }, snap.Enrolled);
        Assert.Equal(new[] { "c" }, snap.Waitlist);
    }

    [Fact]
    public async Task Drop_Twice_SecondIsNoOp_AndPromotesNobodyElse()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Enroll("c");
        await h.Drop("a");                       // b promoted

        var again = await h.Drop("a");

        Assert.Equal(DropOutcome.NotEnrolled, again.Outcome);
        Assert.Null(again.PromotedLearnerId);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "b" }, snap.Enrolled);
        Assert.Equal(new[] { "c" }, snap.Waitlist);
    }

    [Fact]
    public async Task Drop_KnownLearnerWhoNeverJoined_ReturnsNotEnrolled()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");

        var result = await h.Drop("b");

        Assert.Equal(DropOutcome.NotEnrolled, result.Outcome);
        Assert.Equal(new[] { "a" }, (await h.Snapshot()).Enrolled);
    }

    [Theory]
    [InlineData("ghost")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Drop_UnknownOrBlankLearner_ReturnsNotFound(string? id)
    {
        var h = new Harness(capacity: 1).Eligible("a");
        await h.Enroll("a");

        var result = await h.Service.DropAsync(id);

        Assert.Equal(DropOutcome.NotFound, result.Outcome);
        Assert.Equal(new[] { "a" }, (await h.Snapshot()).Enrolled);
    }
}
