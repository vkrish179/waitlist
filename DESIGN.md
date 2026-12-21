# Design: course enrollment, drop and FIFO waitlist

One course, a fixed capacity, a prerequisite rule, and a first-come-first-served waitlist. No starter project
was provided, so this is built from scratch on the **in-memory fallback**: all state lives in process memory,
nothing is persisted, and a restart empties the course.

## Service boundary

- **`src/Enrollment.Core`** holds all behaviour and has no ASP.NET dependency. Its public surface is
  `ICourseEnrollmentService`: `EnrollAsync(learnerId)`, `DropAsync(learnerId)`, `GetSnapshotAsync()`.
  Collaborators are injected: `CourseDefinition`, `ILearnerDirectory`, `IEventPublisher`.
- **`src/Enrollment.Api`** is thin: DI registration, seed learners, and mapping outcomes to HTTP. It holds no rules.
- **`tests/Enrollment.Tests`** references Core only and builds the service directly (no DI, no HTTP).

Every request returns an outcome, never an exception. Unknown or blank learner IDs are `NotFound`.

| Enroll outcome | HTTP | Drop outcome | HTTP |
|---|---|---|---|
| `Enrolled` | 201 | `Dropped` | 200 |
| `Waitlisted` (with position) | 202 | `RemovedFromWaitlist` | 200 |
| `AlreadyEnrolled`, `AlreadyWaitlisted` | 409 | `NotEnrolled` | 409 |
| `NotEligible` | 422 | `NotFound` | 404 |
| `NotFound` | 404 | | |

## Data design

- `CourseDefinition`: course ID, capacity (> 0) and a list of required course IDs, which may be empty. It is
  immutable; the required IDs are copied on construction.
- `Learner(Id, CompletedCourseIds)` in an `ILearnerDirectory` (`InMemoryLearnerDirectory`, a `ConcurrentDictionary`).
  Learners are seeded at startup; there is no create endpoint. **Eligible = has completed every required course.**
- `CourseRoster` (internal): two lists of learner IDs, `enrolled` and `waitlist` (join order). Not thread-safe by
  design. It throws `InvalidOperationException` if an operation would break capacity or duplicate a learner,
  as a backstop behind the service's own checks.
- `RosterSnapshot`: copies of both lists, taken under the lock.

## Invariants

1. Enrolled count never exceeds capacity.
2. A learner appears at most once, and never on both lists.
3. Waitlist order is join order. It changes only by removal; a skipped (ineligible) waiter keeps their place.
4. Anyone enrolled or promoted was eligible at the moment of that decision. Ineligible learners are never
   enrolled, waitlisted or promoted.
5. **After every seat-freeing drop and every accepted enroll, there is no free seat while an eligible waiter
   exists.** This is not true at every moment: eligibility can change outside the service (the directory is
   updated), and a drop of a waitlisted learner does not scan (see README, Limitations).
6. **A rejected request changes nothing and publishes nothing.**
7. Each state change publishes exactly one event, in the order the changes happened.

## How promotion works

`PromoteWaitersAsync` runs: while a seat is free, find the earliest waiter who is eligible *now*, move them into
the seat, publish `LearnerPromoted`. Ineligible waiters are skipped silently and stay in place.

It runs in exactly two places:
- **`Drop` of a seat holder**, after the seat is freed. The result carries the first promoted learner.
- **`Enroll`, only after the request has passed every rejection check** (`NotFound`, `AlreadyEnrolled`,
  `AlreadyWaitlisted`, `NotEligible`), and before the seat decision. This stops a newcomer from taking a seat
  an eligible waiter is entitled to. The newcomer only gets a seat that is still free after the scan.

So the scan never runs for a rejected request. One consequence: a waiter who calls `Enroll` themselves gets
`AlreadyWaitlisted`; they are promoted by the next accepted request, not by their own.

## Concurrency

One `SemaphoreSlim(1,1)` per service instance guards all state. Every public operation, including
`GetSnapshotAsync`, takes it for its whole duration: rejection checks, seat counting, promotion, mutation and
publishing. (`SemaphoreSlim` rather than `lock` because the operations are async.) The wait is outside the
`try`, so a cancelled wait never releases a lock it does not hold. The service must be a **singleton**: the
roster and the lock live in the instance, so a scoped registration would give each request its own empty course.
Snapshots and the test publisher's event list are copies, so callers cannot change internal state. Eligibility
lookups go to the directory, which is thread-safe but not under the service lock.

## Events

`IEventPublisher.PublishAsync(IDomainEvent)`; the only implementation is `InMemoryEventPublisher`, which tests
use to assert on events. Events carry `EventId`, `OccurredAt` and `LearnerId`.

| Change | Event |
|---|---|
| Seat taken directly | `LearnerEnrolled` |
| Joined waitlist | `LearnerWaitlisted` |
| Left a seat or the queue | `LearnerDropped` (`FromWaitlist` flag) |
| Waiter given a seat | `LearnerPromoted` (instead of, not in addition to, `LearnerEnrolled`) |

A drop that frees a seat for a waiter publishes `LearnerDropped` then `LearnerPromoted`.

**Why inside the lock:** each event is published right after the state change it describes, so event order is
exactly state-change order and tests can replay the log. That is safe only because the in-memory publisher
cannot block or fail. Once state has changed, the event is published without the caller's cancellation token,
so a cancelled request cannot leave a change with no event.

## RabbitMQ later (not built)

A `RabbitMqEventPublisher : IEventPublisher` replaces the DI registration; the service does not change.
What would change around it:
- **Do not await the broker while holding the lock.** A slow broker would stall every enroll and drop. Moving
  the publish outside the lock loses the ordering guarantee above, so events would need a **sequence number**
  assigned inside the lock (not present today), letting consumers detect gaps and stale events.
- **Outbox.** State change and event must be committed together, otherwise a crash between them loses the
  event. The fix is an outbox written in the same transaction as the state, drained by a relay. That needs a
  durable store, which this in-memory version does not have.
- **Idempotent consumers.** Delivery would be at-least-once, so consumers must tolerate duplicates. `EventId`
  already exists for de-duplication.
- Publish only after the state change has succeeded, never speculatively.

## Assumptions and tradeoffs

- **Skip-and-keep, not remove,** for an ineligible waiter at the front. It is fair if the data is corrected and
  loses nothing silently, but stale entries stay in the queue and count towards waitlist positions.
- **One global lock** serialises everything. Simple and obviously correct; throughput is irrelevant at this size.
- **One course, configured at startup** (the demo uses CS201, capacity 2, requires MATH101). Learners are seeded.
- **Dropping while waitlisted is allowed** (`RemovedFromWaitlist`). A learner who drops and re-enrolls joins the back.
- **Blank or unknown IDs are `NotFound` (404)**; there is no separate 400 validation.
- **Roster lookups are linear** (`List.Contains`). Fine at this scale.
