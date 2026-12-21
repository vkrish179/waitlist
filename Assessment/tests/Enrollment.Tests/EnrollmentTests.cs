using Enrollment.Core;

namespace Enrollment.Tests;

public class EnrollmentTests
{
    [Fact]
    public async Task Enroll_WithFreeSeat_Enrolls()
    {
        var h = new Harness(capacity: 2).Eligible("a");

        var result = await h.Enroll("a");

        Assert.Equal(EnrollmentOutcome.Enrolled, result.Outcome);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "a" }, snap.Enrolled);
        Assert.Empty(snap.Waitlist);
    }

    [Fact]
    public async Task Enroll_WhenFull_WaitlistsInOrder()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");

        var a = await h.Enroll("a");
        var b = await h.Enroll("b");
        var c = await h.Enroll("c");

        Assert.Equal(EnrollmentOutcome.Enrolled, a.Outcome);
        Assert.Equal(EnrollmentOutcome.Waitlisted, b.Outcome);
        Assert.Equal(1, b.WaitlistPosition);
        Assert.Equal(EnrollmentOutcome.Waitlisted, c.Outcome);
        Assert.Equal(2, c.WaitlistPosition);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "a" }, snap.Enrolled);
        Assert.Equal(new[] { "b", "c" }, snap.Waitlist);
    }

    [Fact]
    public async Task Enroll_Twice_ReturnsAlreadyEnrolled_AndChangesNothing()
    {
        var h = new Harness(capacity: 2).Eligible("a");
        await h.Enroll("a");

        var again = await h.Enroll("a");

        Assert.Equal(EnrollmentOutcome.AlreadyEnrolled, again.Outcome);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "a" }, snap.Enrolled);
        Assert.Empty(snap.Waitlist);
    }

    [Fact]
    public async Task Enroll_WhileWaitlisted_ReturnsAlreadyWaitlisted_NoDuplicate()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b");
        await h.Enroll("a");
        await h.Enroll("b");

        var again = await h.Enroll("b");

        Assert.Equal(EnrollmentOutcome.AlreadyWaitlisted, again.Outcome);
        Assert.Equal(new[] { "b" }, (await h.Snapshot()).Waitlist);
    }

    [Fact]
    public async Task Enroll_Ineligible_WithFreeSeat_IsRejected()
    {
        var h = new Harness(capacity: 2).Ineligible("x");

        var result = await h.Enroll("x");

        Assert.Equal(EnrollmentOutcome.NotEligible, result.Outcome);
        var snap = await h.Snapshot();
        Assert.Empty(snap.Enrolled);
        Assert.Empty(snap.Waitlist);
    }

    [Fact]
    public async Task Enroll_Ineligible_WhenFull_IsNotWaitlisted()
    {
        var h = new Harness(capacity: 1).Eligible("a").Ineligible("x");
        await h.Enroll("a");

        var result = await h.Enroll("x");

        Assert.Equal(EnrollmentOutcome.NotEligible, result.Outcome);
        Assert.Empty((await h.Snapshot()).Waitlist);
    }

    [Fact]
    public async Task Enroll_NeedsEveryRequiredCourse()
    {
        var h = new Harness(capacity: 2, required: new[] { "MATH101", "CS101" });
        h.Learners.Register("partial", "MATH101");
        h.Learners.Register("full", "MATH101", "CS101");

        Assert.Equal(EnrollmentOutcome.NotEligible, (await h.Enroll("partial")).Outcome);
        Assert.Equal(EnrollmentOutcome.Enrolled, (await h.Enroll("full")).Outcome);
    }

    [Fact]
    public async Task Enroll_WithNoPrerequisites_EveryoneIsEligible()
    {
        var h = new Harness(capacity: 1, required: Array.Empty<string>()).Ineligible("a");

        Assert.Equal(EnrollmentOutcome.Enrolled, (await h.Enroll("a")).Outcome);
    }

    [Theory]
    [InlineData("ghost")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Enroll_UnknownOrBlankLearner_ReturnsNotFound(string? id)
    {
        var h = new Harness(capacity: 1).Eligible("a");

        var result = await h.Service.EnrollAsync(id);

        Assert.Equal(EnrollmentOutcome.NotFound, result.Outcome);
        var snap = await h.Snapshot();
        Assert.Empty(snap.Enrolled);
        Assert.Empty(snap.Waitlist);
    }

    // A seat is free but a waiter is entitled to it (they were ineligible when it opened and
    // have since become eligible). A newcomer must not take it.
    [Fact]
    public async Task Enroll_NewcomerCannotJumpAheadOfEligibleWaiter()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");                // waitlisted
        h.Ineligible("b");                  // b loses eligibility...
        await h.Drop("a");                  // ...so the seat opens but stays empty
        Assert.Empty((await h.Snapshot()).Enrolled);
        h.Eligible("b");                    // b is eligible again; seat is still free

        var c = await h.Enroll("c");        // the scan must give the seat to b first

        Assert.Equal(EnrollmentOutcome.Waitlisted, c.Outcome);
        Assert.Equal(1, c.WaitlistPosition);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "b" }, snap.Enrolled);
        Assert.Equal(new[] { "c" }, snap.Waitlist);
        Assert.Equal(
            new[] { "LearnerEnrolled:a", "LearnerWaitlisted:b", "LearnerDropped:a", "LearnerPromoted:b", "LearnerWaitlisted:c" },
            h.EventLog());
    }

    // Setup: capacity 2, a holds a seat, b is waitlisted and entitled to the second seat, which is open.
    // (b lost eligibility while z dropped, so nobody was promoted; b is eligible again now.)
    private static async Task<Harness> SeatOpenAndWaiterPromotable()
    {
        var h = new Harness(capacity: 2).Eligible("a", "z", "b");
        await h.Enroll("a");
        await h.Enroll("z");
        await h.Enroll("b");                // waitlisted
        h.Ineligible("b");
        await h.Drop("z");                  // seat opens, b skipped
        h.Eligible("b");                    // b promotable again
        h.Learners.Register("x");           // a known learner who is not eligible
        return h;
    }

    // A rejected request must be a pure no-op, even when a promotable waiter exists: no promotion,
    // no state change, no event.
    [Theory]
    [InlineData("ghost", EnrollmentOutcome.NotFound)]
    [InlineData(null, EnrollmentOutcome.NotFound)]
    [InlineData("x", EnrollmentOutcome.NotEligible)]
    [InlineData("a", EnrollmentOutcome.AlreadyEnrolled)]
    [InlineData("b", EnrollmentOutcome.AlreadyWaitlisted)]
    public async Task RejectedEnroll_WhilePromotableWaiterExists_ChangesNothing_AndPublishesNothing(
        string? id, EnrollmentOutcome expected)
    {
        var h = await SeatOpenAndWaiterPromotable();
        var before = await h.Snapshot();
        var eventsBefore = h.EventLog();
        Assert.Equal(new[] { "a" }, before.Enrolled);      // precondition: seat is open...
        Assert.Equal(new[] { "b" }, before.Waitlist);      // ...and b is waiting for it

        var result = await h.Service.EnrollAsync(id);

        Assert.Equal(expected, result.Outcome);
        var after = await h.Snapshot();
        Assert.Equal(before.Enrolled, after.Enrolled);
        Assert.Equal(before.Waitlist, after.Waitlist);
        Assert.Equal(eventsBefore, h.EventLog());
    }

    // The flip side: if every waiter is still ineligible, the open seat is fair game.
    [Fact]
    public async Task Enroll_NewcomerTakesOpenSeat_WhenAllWaitersAreIneligible()
    {
        var h = new Harness(capacity: 1).Eligible("a", "b", "c");
        await h.Enroll("a");
        await h.Enroll("b");
        h.Ineligible("b");
        await h.Drop("a");

        var c = await h.Enroll("c");

        Assert.Equal(EnrollmentOutcome.Enrolled, c.Outcome);
        var snap = await h.Snapshot();
        Assert.Equal(new[] { "c" }, snap.Enrolled);
        Assert.Equal(new[] { "b" }, snap.Waitlist);   // b keeps their place
    }
}
