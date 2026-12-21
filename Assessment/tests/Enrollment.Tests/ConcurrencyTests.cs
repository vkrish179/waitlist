using Enrollment.Core;

namespace Enrollment.Tests;

/// <remarks>
/// Every learner in these tests is eligible, which lets <see cref="ReplayEventLog"/> check the strong
/// "a newcomer never takes a seat while someone waits" and "promotion is strictly FIFO" rules.
/// Each scenario is repeated <see cref="Iterations"/> times on a fresh course, and uses a publisher that
/// yields inside the critical section so an unlocked service would be interleaved almost every time.
/// </remarks>
public class ConcurrencyTests
{
    private const int Iterations = 20;

    /// <summary>
    /// Queues every operation on the thread pool, waits until ALL of them are parked at a start gate,
    /// then releases them at once. (Plain Task.Run + WhenAll lets early tasks finish before late ones
    /// start, so nothing overlaps.)
    /// </summary>
    private static async Task<T[]> RunTogether<T>(IReadOnlyList<Func<Task<T>>> operations)
    {
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;

        var tasks = operations.Select(op => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref arrived) == operations.Count) allArrived.TrySetResult();
            await go.Task;
            return await op();
        })).ToArray();

        await allArrived.Task;
        go.SetResult();
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Re-applies the published events, in order, to a model roster and checks every step is legal,
    /// then checks the model ends exactly where the real roster is. Events are published inside the
    /// lock, so their order is the order the state actually changed.
    /// </summary>
    private static void ReplayEventLog(Harness h, int capacity, RosterSnapshot final)
    {
        var enrolled = new List<string>();
        var waitlist = new List<string>();

        foreach (var e in h.Events.Events)
        {
            var id = e.LearnerId;
            switch (e)
            {
                case LearnerEnrolled:
                    Assert.True(enrolled.Count < capacity, $"{id} enrolled into a full course");
                    Assert.True(waitlist.Count == 0, $"{id} took a seat while {string.Join(",", waitlist)} waited");
                    Assert.False(enrolled.Contains(id), $"{id} enrolled twice");
                    enrolled.Add(id);
                    break;
                case LearnerWaitlisted:
                    Assert.True(enrolled.Count == capacity, $"{id} waitlisted while a seat was free");
                    Assert.False(enrolled.Contains(id) || waitlist.Contains(id), $"{id} is already on the roster");
                    waitlist.Add(id);
                    break;
                case LearnerDropped d:
                    Assert.True(d.FromWaitlist ? waitlist.Remove(id) : enrolled.Remove(id), $"{id} dropped but was not there");
                    break;
                case LearnerPromoted:
                    Assert.True(enrolled.Count < capacity, $"{id} promoted into a full course");
                    Assert.True(waitlist.Count > 0 && waitlist[0] == id, $"{id} promoted out of FIFO order (head is {waitlist.FirstOrDefault()})");
                    waitlist.RemoveAt(0);
                    enrolled.Add(id);
                    break;
            }
            Assert.True(enrolled.Count <= capacity);
            Assert.Empty(enrolled.Intersect(waitlist));
        }

        Assert.Equal(enrolled, final.Enrolled);
        Assert.Equal(waitlist, final.Waitlist);
    }

    [Fact]
    public async Task ManyLearnersEnrollingAtOnce_NeverExceedCapacity_AndKeepAllInvariants()
    {
        const int capacity = 10, learners = 200;

        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var ids = Enumerable.Range(0, learners).Select(i => $"learner-{i}").ToArray();
            var h = new Harness(capacity, yieldingPublisher: true).Eligible(ids);

            var results = await RunTogether(
                ids.Select<string, Func<Task<EnrollmentResult>>>(id => () => h.Enroll(id)).ToArray());

            Assert.Equal(capacity, results.Count(r => r.Outcome == EnrollmentOutcome.Enrolled));
            Assert.Equal(learners - capacity, results.Count(r => r.Outcome == EnrollmentOutcome.Waitlisted));

            // Waitlist positions are handed out exactly once each: 1..190.
            var positions = results.Where(r => r.Outcome == EnrollmentOutcome.Waitlisted)
                .Select(r => r.WaitlistPosition!.Value).OrderBy(p => p).ToArray();
            Assert.Equal(Enumerable.Range(1, learners - capacity), positions);

            var snap = await h.Snapshot();
            Assert.Equal(capacity, snap.Enrolled.Count);
            Assert.Equal(learners - capacity, snap.Waitlist.Count);
            Assert.Empty(snap.Enrolled.Intersect(snap.Waitlist));
            Assert.Equal(learners, snap.Enrolled.Concat(snap.Waitlist).Distinct().Count());
            Assert.Equal(capacity, h.Events.Events.OfType<LearnerEnrolled>().Count());
            Assert.Equal(learners - capacity, h.Events.Events.OfType<LearnerWaitlisted>().Count());
            ReplayEventLog(h, capacity, snap);
        }
    }

    [Fact]
    public async Task SameLearnerEnrollingRepeatedlyAtOnce_IsEnrolledExactlyOnce()
    {
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var h = new Harness(capacity: 3, yieldingPublisher: true).Eligible("a");

            var results = await RunTogether(
                Enumerable.Range(0, 40).Select<int, Func<Task<EnrollmentResult>>>(_ => () => h.Enroll("a")).ToArray());

            Assert.Equal(1, results.Count(r => r.Outcome == EnrollmentOutcome.Enrolled));
            Assert.Equal(39, results.Count(r => r.Outcome == EnrollmentOutcome.AlreadyEnrolled));
            Assert.Equal(new[] { "a" }, (await h.Snapshot()).Enrolled);
            Assert.Single(h.Events.Events);
        }
    }

    // Enrolls and drops (of seat holders AND of waiters) all racing each other.
    [Fact]
    public async Task EnrollsAndDropsAtTheSameTime_KeepAllInvariants()
    {
        const int capacity = 5;

        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var seated = Enumerable.Range(0, 5).Select(i => $"e{i}").ToArray();     // hold the 5 seats
            var queued = Enumerable.Range(0, 10).Select(i => $"w{i}").ToArray();    // waiting, in this order
            var newcomers = Enumerable.Range(0, 30).Select(i => $"n{i}").ToArray(); // arrive during the race
            var h = new Harness(capacity, yieldingPublisher: true).Eligible(seated).Eligible(queued).Eligible(newcomers);
            foreach (var id in seated.Concat(queued)) await h.Enroll(id);           // sequential setup

            var operations = new List<Func<Task<string>>>();
            var droppedWaiters = queued.Take(3).ToArray();      // may already have been promoted when their drop runs
            operations.AddRange(seated.Select<string, Func<Task<string>>>(id => async () => $"drop:{id}:{(await h.Drop(id)).Outcome}"));
            operations.AddRange(droppedWaiters.Select<string, Func<Task<string>>>(id => async () => $"drop:{id}:{(await h.Drop(id)).Outcome}"));
            operations.AddRange(newcomers.Select<string, Func<Task<string>>>(id => async () => $"enroll:{id}:{(await h.Enroll(id)).Outcome}"));

            var outcomes = await RunTogether(operations);

            // Every request is legitimate, so none may be rejected.
            foreach (var id in seated)          // a seat holder can only ever be Dropped
                Assert.Contains($"drop:{id}:Dropped", outcomes);
            foreach (var id in droppedWaiters)  // a waiter is dropped from the queue, or from a seat if promoted first
                Assert.True(outcomes.Contains($"drop:{id}:Dropped") || outcomes.Contains($"drop:{id}:RemovedFromWaitlist"), id);
            foreach (var id in newcomers)
                Assert.True(outcomes.Contains($"enroll:{id}:Enrolled") || outcomes.Contains($"enroll:{id}:Waitlisted"), id);

            var snap = await h.Snapshot();
            var expectedSurvivors = queued.Skip(3).Concat(newcomers).OrderBy(x => x).ToArray();   // 7 + 30
            Assert.Equal(capacity, snap.Enrolled.Count);                                           // demand >> seats
            Assert.Empty(snap.Enrolled.Intersect(snap.Waitlist));
            Assert.Equal(expectedSurvivors, snap.Enrolled.Concat(snap.Waitlist).OrderBy(x => x).ToArray());
            ReplayEventLog(h, capacity, snap);
        }
    }
}
