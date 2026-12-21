namespace Enrollment.Core;

public interface ICourseEnrollmentService
{
    Task<EnrollmentResult> EnrollAsync(string? learnerId, CancellationToken cancellationToken = default);
    Task<DropResult> DropAsync(string? learnerId, CancellationToken cancellationToken = default);
    Task<RosterSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Enrollment, drop and FIFO waitlist for one course. Every public operation runs entirely
/// inside one lock, so the roster is never observed or changed half-way through an operation.
/// Register as a singleton: the state and the lock live in this instance.
/// </summary>
public sealed class CourseEnrollmentService : ICourseEnrollmentService
{
    private readonly CourseDefinition _course;
    private readonly ILearnerDirectory _learners;
    private readonly IEventPublisher _events;
    private readonly CourseRoster _roster;

    // SemaphoreSlim rather than `lock` because the operations are async (a lock can't span an await).
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CourseEnrollmentService(CourseDefinition course, ILearnerDirectory learners, IEventPublisher events)
    {
        _course = course ?? throw new ArgumentNullException(nameof(course));
        _learners = learners ?? throw new ArgumentNullException(nameof(learners));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _roster = new CourseRoster(course.Capacity);
    }

    public async Task<EnrollmentResult> EnrollAsync(string? learnerId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Rejections come first and are pure no-ops: they never change state or publish anything.
            var learner = Find(learnerId);
            if (learner is null) return new(EnrollmentOutcome.NotFound);
            if (_roster.IsEnrolled(learner.Id)) return new(EnrollmentOutcome.AlreadyEnrolled);
            if (_roster.IsWaitlisted(learner.Id)) return new(EnrollmentOutcome.AlreadyWaitlisted);
            if (!_course.IsEligible(learner)) return new(EnrollmentOutcome.NotEligible);

            // This request is accepted. Settle the queue before deciding anything: if a seat is free
            // and an eligible waiter is entitled to it, they get it now, so the newcomer can never
            // jump ahead. The newcomer only takes a seat that is still free after this scan.
            await PromoteWaitersAsync();

            if (_roster.HasFreeSeat)
            {
                _roster.Enroll(learner.Id);
                await PublishAsync(new LearnerEnrolled(learner.Id));
                return new(EnrollmentOutcome.Enrolled);
            }

            var position = _roster.AddToWaitlist(learner.Id);
            await PublishAsync(new LearnerWaitlisted(learner.Id));
            return new(EnrollmentOutcome.Waitlisted, position);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DropResult> DropAsync(string? learnerId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var learner = Find(learnerId);
            if (learner is null) return new(DropOutcome.NotFound);

            if (_roster.RemoveEnrolled(learner.Id))
            {
                await PublishAsync(new LearnerDropped(learner.Id, FromWaitlist: false));
                var promoted = await PromoteWaitersAsync();
                return new(DropOutcome.Dropped, promoted);
            }

            if (_roster.RemoveFromWaitlist(learner.Id))
            {
                await PublishAsync(new LearnerDropped(learner.Id, FromWaitlist: true));
                return new(DropOutcome.RemovedFromWaitlist);
            }

            return new(DropOutcome.NotEnrolled);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RosterSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try { return _roster.Snapshot(); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// While a seat is free, gives it to the earliest waiter who is eligible right now. Ineligible
    /// waiters are skipped and keep their place. Caller must hold the lock.
    /// </summary>
    /// <returns>The first learner promoted, or null if nobody was.</returns>
    private async Task<string?> PromoteWaitersAsync()
    {
        string? first = null;
        while (_roster.HasFreeSeat)
        {
            var next = _roster.FirstEligibleWaiter(IsEligible);
            if (next is null) break;

            _roster.Promote(next);
            await PublishAsync(new LearnerPromoted(next));
            first ??= next;
        }
        return first;
    }

    // NOTE: events are published INSIDE the lock, right after the state change they describe.
    // That keeps event order identical to state-change order and is safe here because the
    // in-memory publisher can neither block nor fail. A real broker publisher should not be
    // awaited while holding the lock (see the design doc for the outside-the-lock option).
    // Deliberately no CancellationToken: once the state has changed, the event must go out.
    private Task PublishAsync(IDomainEvent domainEvent) => _events.PublishAsync(domainEvent);

    private Learner? Find(string? learnerId) =>
        string.IsNullOrWhiteSpace(learnerId) ? null : _learners.Find(learnerId);

    private bool IsEligible(string learnerId) =>
        _learners.Find(learnerId) is { } learner && _course.IsEligible(learner);
}
