using System.Collections.Concurrent;

namespace Enrollment.Core;

/// <summary>The one course being enrolled into. Immutable.</summary>
public sealed class CourseDefinition
{
    public string CourseId { get; }
    public int Capacity { get; }
    /// <summary>Course IDs a learner must have completed (all of them). May be empty.</summary>
    public IReadOnlyList<string> RequiredCourseIds { get; }

    public CourseDefinition(string courseId, int capacity, IReadOnlyList<string> requiredCourseIds)
    {
        if (string.IsNullOrWhiteSpace(courseId)) throw new ArgumentException("Course ID is required.", nameof(courseId));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        CourseId = courseId;
        Capacity = capacity;
        // Copied so the caller can't change the eligibility rules later by mutating their own collection.
        RequiredCourseIds = (requiredCourseIds ?? throw new ArgumentNullException(nameof(requiredCourseIds))).ToArray();
    }

    /// <summary>Eligible only if every required course has been completed.</summary>
    public bool IsEligible(Learner learner) =>
        RequiredCourseIds.All(learner.CompletedCourseIds.Contains);
}

public sealed record Learner(string Id, IReadOnlySet<string> CompletedCourseIds);

public interface ILearnerDirectory
{
    Learner? Find(string learnerId);
}

/// <summary>
/// Thread-safe in-memory learner lookup. <see cref="Register"/> replaces an existing learner,
/// which is how tests change someone's completed courses mid-scenario.
/// </summary>
public sealed class InMemoryLearnerDirectory : ILearnerDirectory
{
    private readonly ConcurrentDictionary<string, Learner> _learners = new(StringComparer.Ordinal);

    public void Register(string learnerId, params string[] completedCourseIds) =>
        _learners[learnerId] = new Learner(learnerId, completedCourseIds.ToHashSet(StringComparer.Ordinal));

    public Learner? Find(string learnerId) => _learners.GetValueOrDefault(learnerId);
}
