namespace Enrollment.Core;

/// <summary>
/// Plain roster state: who holds a seat and who is waiting, in order. NOT thread-safe by design;
/// <see cref="CourseEnrollmentService"/> serialises every access. Guards below protect the
/// invariants (capacity, no duplicates, never in both lists) even against a programming mistake.
/// </summary>
internal sealed class CourseRoster
{
    private readonly List<string> _enrolled = new();
    private readonly List<string> _waitlist = new();

    public int Capacity { get; }

    public CourseRoster(int capacity) => Capacity = capacity;

    public bool HasFreeSeat => _enrolled.Count < Capacity;
    public bool IsEnrolled(string id) => _enrolled.Contains(id);
    public bool IsWaitlisted(string id) => _waitlist.Contains(id);

    public void Enroll(string id)
    {
        if (!HasFreeSeat) throw new InvalidOperationException("Course is full.");
        if (IsEnrolled(id) || IsWaitlisted(id)) throw new InvalidOperationException("Learner is already on the roster.");
        _enrolled.Add(id);
    }

    /// <returns>The learner's 1-based position.</returns>
    public int AddToWaitlist(string id)
    {
        if (IsEnrolled(id) || IsWaitlisted(id)) throw new InvalidOperationException("Learner is already on the roster.");
        _waitlist.Add(id);
        return _waitlist.Count;
    }

    public bool RemoveEnrolled(string id) => _enrolled.Remove(id);
    public bool RemoveFromWaitlist(string id) => _waitlist.Remove(id);

    /// <summary>The earliest waiter satisfying <paramref name="isEligible"/>; ineligible ones are skipped, not removed.</summary>
    public string? FirstEligibleWaiter(Func<string, bool> isEligible) => _waitlist.FirstOrDefault(isEligible);

    /// <summary>Moves a waiter into a free seat.</summary>
    public void Promote(string id)
    {
        if (!HasFreeSeat) throw new InvalidOperationException("Course is full.");
        if (!_waitlist.Remove(id)) throw new InvalidOperationException("Learner is not on the waitlist.");
        _enrolled.Add(id);
    }

    public RosterSnapshot Snapshot() => new(Capacity, _enrolled.ToArray(), _waitlist.ToArray());
}
