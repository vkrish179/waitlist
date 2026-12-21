using Enrollment.Core;

namespace Enrollment.Tests;

public class EventTests
{
    [Fact]
    public async Task Enrolled_PublishesLearnerEnrolled()
    {
        var h = new Harness(capacity: 1).Eligible("a");

        await h.Enroll("a");

        Assert.Equal(new[] { "LearnerEnrolled:a" }, h.EventLog());
    }

    [Fact]
    public async Task Waitlisted_PublishesLearnerWaitlisted()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");

        await h.Enroll("b");

        Assert.Equal(new[] { "LearnerEnrolled:a", "LearnerWaitlisted:b" }, h.EventLog());
    }

    [Fact]
    public async Task DropWithWaiter_PublishesDropped_ThenPromoted_AndNoEnrolledForThePromotion()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        await h.Enroll("b");

        await h.Drop("a");

        Assert.Equal(
            new[] { "LearnerEnrolled:a", "LearnerWaitlisted:b", "LearnerDropped:a", "LearnerPromoted:b" },
            h.EventLog());
        var dropped = Assert.IsType<LearnerDropped>(h.Events.Events[2]);
        Assert.False(dropped.FromWaitlist);
    }

    [Fact]
    public async Task DropFromWaitlist_PublishesDropped_FlaggedAsFromWaitlist()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        await h.Enroll("b");

        await h.Drop("b");

        var dropped = Assert.IsType<LearnerDropped>(h.Events.Events[^1]);
        Assert.Equal("b", dropped.LearnerId);
        Assert.True(dropped.FromWaitlist);
        Assert.Equal(3, h.Events.Events.Count);
    }

    [Fact]
    public async Task EveryEvent_HasItsOwnEventId_AndTimestamp()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        await h.Enroll("b");
        await h.Drop("a");

        var events = h.Events.Events;
        Assert.Equal(events.Count, events.Select(e => e.EventId).Distinct().Count());
        Assert.All(events, e =>
        {
            Assert.NotEqual(Guid.Empty, e.EventId);
            Assert.NotEqual(default, e.OccurredAt);
        });
    }

    // ---- Rejected requests publish nothing --------------------------------------------------

    [Fact]
    public async Task AlreadyEnrolled_PublishesNothing()
    {
        var h = new Harness(capacity: 1).Eligible("a");
        await h.Enroll("a");
        var before = h.Events.Events.Count;

        Assert.Equal(EnrollmentOutcome.AlreadyEnrolled, (await h.Enroll("a")).Outcome);

        Assert.Equal(before, h.Events.Events.Count);
    }

    [Fact]
    public async Task AlreadyWaitlisted_PublishesNothing()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        await h.Enroll("b");
        var before = h.Events.Events.Count;

        Assert.Equal(EnrollmentOutcome.AlreadyWaitlisted, (await h.Enroll("b")).Outcome);

        Assert.Equal(before, h.Events.Events.Count);
    }

    [Fact]
    public async Task NotEligible_PublishesNothing()
    {
        var h = new Harness(capacity: 1).Ineligible("x");

        Assert.Equal(EnrollmentOutcome.NotEligible, (await h.Enroll("x")).Outcome);

        Assert.Empty(h.Events.Events);
    }

    [Fact]
    public async Task EnrollNotFound_PublishesNothing()
    {
        var h = new Harness(capacity: 1);

        Assert.Equal(EnrollmentOutcome.NotFound, (await h.Enroll("ghost")).Outcome);
        Assert.Equal(EnrollmentOutcome.NotFound, (await h.Service.EnrollAsync(null)).Outcome);

        Assert.Empty(h.Events.Events);
    }

    [Fact]
    public async Task DropNotEnrolled_PublishesNothing()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        var before = h.Events.Events.Count;

        Assert.Equal(DropOutcome.NotEnrolled, (await h.Drop("b")).Outcome);

        Assert.Equal(before, h.Events.Events.Count);
    }

    [Fact]
    public async Task RepeatedDrop_PublishesNothingTheSecondTime()
    {
        var h = new Harness(capacity: 1).Eligible("a");
        await h.Enroll("a");
        await h.Drop("a");
        var before = h.Events.Events.Count;

        Assert.Equal(DropOutcome.NotEnrolled, (await h.Drop("a")).Outcome);

        Assert.Equal(before, h.Events.Events.Count);
    }

    [Fact]
    public async Task DropNotFound_PublishesNothing()
    {
        var h = new Harness(capacity: 1);

        Assert.Equal(DropOutcome.NotFound, (await h.Drop("ghost")).Outcome);
        Assert.Equal(DropOutcome.NotFound, (await h.Service.DropAsync("")).Outcome);

        Assert.Empty(h.Events.Events);
    }
}
