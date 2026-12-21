using Enrollment.Core;

namespace Enrollment.Tests;

/// <summary>Wires a service with in-memory collaborators. No DI needed in tests.</summary>
internal sealed class Harness
{
    public const string Prereq = "MATH101";

    public InMemoryLearnerDirectory Learners { get; } = new();
    public InMemoryEventPublisher Events { get; } = new();
    public CourseEnrollmentService Service { get; }

    /// <param name="required">Required course IDs. Null means the default single prerequisite.</param>
    /// <param name="yieldingPublisher">
    /// Publish with an <c>await Task.Yield()</c> inside the service's critical section. Concurrency tests use
    /// this to widen the race window, so a missing lock is caught reliably instead of by luck.
    /// </param>
    public Harness(int capacity, string[]? required = null, bool yieldingPublisher = false)
    {
        var course = new CourseDefinition("CS201", capacity, required ?? new[] { Prereq });
        IEventPublisher publisher = yieldingPublisher ? new YieldingPublisher(Events) : Events;
        Service = new CourseEnrollmentService(course, Learners, publisher);
    }

    private sealed class YieldingPublisher : IEventPublisher
    {
        private readonly InMemoryEventPublisher _inner;
        public YieldingPublisher(InMemoryEventPublisher inner) => _inner = inner;

        public async Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            await _inner.PublishAsync(domainEvent, cancellationToken);
        }
    }

    /// <summary>Registers (or re-registers) a learner who has completed the prerequisite.</summary>
    public Harness Eligible(params string[] ids)
    {
        foreach (var id in ids) Learners.Register(id, Prereq);
        return this;
    }

    /// <summary>Registers (or re-registers) a learner with no completed courses.</summary>
    public Harness Ineligible(params string[] ids)
    {
        foreach (var id in ids) Learners.Register(id);
        return this;
    }

    public Task<EnrollmentResult> Enroll(string id) => Service.EnrollAsync(id);
    public Task<DropResult> Drop(string id) => Service.DropAsync(id);
    public Task<RosterSnapshot> Snapshot() => Service.GetSnapshotAsync();

    /// <summary>Published events as "TypeName:learnerId", in order.</summary>
    public string[] EventLog() => Events.Events.Select(e => $"{e.GetType().Name}:{e.LearnerId}").ToArray();
}
