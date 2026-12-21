namespace Enrollment.Core;

public interface IDomainEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredAt { get; }
    string LearnerId { get; }
}

public abstract record DomainEvent(string LearnerId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTimeOffset OccurredAt { get; } = DateTimeOffset.UtcNow;
}

public sealed record LearnerEnrolled(string LearnerId) : DomainEvent(LearnerId);
public sealed record LearnerWaitlisted(string LearnerId) : DomainEvent(LearnerId);
/// <summary>A learner left a seat (<c>FromWaitlist == false</c>) or the queue (<c>true</c>).</summary>
public sealed record LearnerDropped(string LearnerId, bool FromWaitlist) : DomainEvent(LearnerId);
/// <summary>A waiter was given a seat. Published instead of (not in addition to) <see cref="LearnerEnrolled"/>.</summary>
public sealed record LearnerPromoted(string LearnerId) : DomainEvent(LearnerId);

public interface IEventPublisher
{
    Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default);
}

/// <summary>Collects events in memory so tests (and nothing else) can inspect them.</summary>
public sealed class InMemoryEventPublisher : IEventPublisher
{
    private readonly object _sync = new();
    private readonly List<IDomainEvent> _events = new();

    /// <summary>A snapshot copy, in publish order.</summary>
    public IReadOnlyList<IDomainEvent> Events
    {
        get { lock (_sync) return _events.ToArray(); }
    }

    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        lock (_sync) _events.Add(domainEvent);
        return Task.CompletedTask;
    }
}
