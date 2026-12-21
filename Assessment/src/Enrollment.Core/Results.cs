namespace Enrollment.Core;

public enum EnrollmentOutcome { Enrolled, Waitlisted, AlreadyEnrolled, AlreadyWaitlisted, NotEligible, NotFound }

/// <param name="WaitlistPosition">1-based position; set only when <see cref="EnrollmentOutcome.Waitlisted"/>.</param>
public sealed record EnrollmentResult(EnrollmentOutcome Outcome, int? WaitlistPosition = null);

public enum DropOutcome { Dropped, RemovedFromWaitlist, NotEnrolled, NotFound }

/// <param name="PromotedLearnerId">Who got the freed seat, if anyone.</param>
public sealed record DropResult(DropOutcome Outcome, string? PromotedLearnerId = null);

/// <summary>Immutable copy of the roster at one moment.</summary>
public sealed record RosterSnapshot(int Capacity, IReadOnlyList<string> Enrolled, IReadOnlyList<string> Waitlist);
