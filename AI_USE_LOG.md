# AI Use Log

Tool: Claude Code (Claude Sonnet 5.5). Project: course enrollment / drop / FIFO waitlist (.NET 8, in-memory, xUnit).
Prompts below are condensed, not verbatim.

---

## Entry 1 — Planning prompt (no code requested)

**Date:** 2026-12-21

**Prompt (condensed):** Small task: enroll, drop and a FIFO waitlist for one course. .NET 8, in-memory store,
xUnit, thin ASP.NET Core API over a service class. No frontend, database, auth or payments. Six rules (enroll
once; enroll if room and prerequisite met; waitlist if full, no duplicates; earliest *eligible* waiter gets a
freed seat; ineligible people never enrolled or promoted; bad requests / double drops never corrupt data).
Asked for: solution layout and dotnet commands, a simple prerequisite rule, how to handle an ineligible person at
the front of the queue (with tradeoffs and a pick), invariants, service methods and result types, race-condition
approach and DI registration, and a test plan including a `Task.WhenAll` concurrency test. Also wanted domain
events through a small `IEventPublisher` with an in-memory implementation, plus notes on plugging in RabbitMQ
later. Explicitly: **do not write code yet, wait for go-ahead.**

**What the AI produced:** A written plan only: three-project layout and commands; "all required course IDs
completed" prerequisite rule; skip-and-keep-place vs remove comparison (recommended skip-and-keep); invariant
list; async service API with one outcome enum + record per operation; `SemaphoreSlim` + singleton DI; event
types; test plan; RabbitMQ notes (publish after state change, outbox / dual-write gap, idempotent consumers,
don't hold the lock over network I/O).

**What I (the human) decided / checked:** Reviewed the plan and chose the prerequisite rule and the
skip-and-keep behaviour (see Entry 2). No code existed at this point, so nothing to verify beyond reading it.

---

## Entry 2 — Build prompt (tests first, then service)

**Date:** 2026-12-21

**Prompt (condensed):** Go ahead with the plan, with these decisions and changes:
- Prerequisite = list of required course IDs (may be empty); eligible only if all completed.
- Ineligible waiter at the front: skip, keep their place.
- Before `Enroll` decides anything, run the same promotion scan so a newcomer can't jump ahead of a waiter;
  add a test.
- Keep publishing events inside the lock for now, with a code comment (outside-the-lock option goes in the
  design doc).
- Add a test where every waiter is ineligible when a seat opens: seat stays open, only `Dropped`, no `Promoted`.
- Remove the weather-forecast sample; seed a few learners in `Program.cs` only, no create-learner endpoint.
- HTTP mapping for drop: Dropped 200, RemovedFromWaitlist 200, NotEnrolled 409, NotFound 404.
- Write xUnit tests first, then the service; single lock per operation; tests for events on every outcome and
  for no events on rejected requests. Run `dotnet test` and show output. Report changed files. Start this log.

**What the AI produced:**
- Scaffolded `CourseEnrollment.slnx` with `Enrollment.Core`, `Enrollment.Api`, `Enrollment.Tests`
  (net8.0); removed template placeholders (`Class1.cs`, `UnitTest1.cs`, the weather sample, the `.http` file).
- Tests first (39 cases; confirmed the suite did not compile before any service code existed), then
  `CourseEnrollmentService` + `CourseRoster`, events, results, learner directory; then `Program.cs`.
- This log.

**Verification performed:**
- `dotnet test`: 39 passed, 0 failed.
- Mutation check: temporarily removed the pre-scan from `EnrollAsync`; exactly one test
  (`Enroll_NewcomerCannotJumpAheadOfEligibleWaiter`) failed as intended. The change was then reverted and the
  suite re-run green.
- Manual smoke test of every HTTP status in the mapping against a temporary local server (since stopped).
  The API itself has no automated tests.

**Things to know / judgement calls the AI made (please review):**
- The machine has only the .NET 9/10/11 SDKs, no 8.x SDK. Projects target `net8.0` and run on the installed
  8.0 runtime; the SDK-generated solution file was `.slnx`, not `.sln`. **[Fixed in Entry 4.]**
- The pre-scan runs at the very start of `Enroll`, before the NotFound / duplicate / eligibility checks, as
  literally requested. A rejected `Enroll` can therefore still promote an entitled waiter and publish a
  `LearnerPromoted` event as a side effect (it cannot publish an event *for the rejected request*).
  **[Fixed in Entry 4: the scan now runs after the rejection checks.]**
- `DropAsync` does not run the pre-scan; it promotes only after freeing a seat.
- Events are published without the caller's `CancellationToken` once state has changed, so a cancelled request
  cannot leave a state change with no event.
- The `AddEnrollment(...)` DI extension from the plan was dropped; registration is inline in `Program.cs`.
- Blank / null learner IDs return `NotFound` (404); there is no separate 400 validation.

---

## Entry 3 — Review prompt ("review it like someone else's PR")

**Date:** 2026-12-21

**Prompt (condensed):** Review what was just written as if it were someone else's PR. Concerns: promotion or
seat counting outside the lock; enrolled count over capacity; a learner on both lists or twice on one; FIFO
breaking after skips or repeat drops; rejected or repeated requests changing state or publishing events; tests
that pass but prove nothing (for each test, would it still pass with the code broken?); thread safety of the
collections and whether the snapshot / event list can be changed from outside; whether `Program.cs` really
registers service, publisher and directory as singletons. Only real problems, with file and line. **No changes.**

**What the AI produced:** A review with 7 findings (no files changed). Clean on: lock coverage, capacity,
duplicate/both-lists guards, collection thread safety, snapshot/event-list copies, singleton registration.
To back the "would the test still pass if the code were broken" question with evidence, it made mutated copies
in the scratchpad (not the project): a "skipped waiters move to the back" version passed all 39 tests, and a
"no lock" version still passed the concurrency tests in 8 of 25 runs.

Findings: (1) a rejected `Enroll` could still promote a waiter and publish `LearnerPromoted` because the scan ran
first; (2) FIFO-after-skip not actually proven by the tests; (3) concurrency tests catch a missing lock only
sometimes; (4) nothing automated guards the singleton registrations; (5) `CourseDefinition` stores the caller's
collection without copying; (6) the in-memory publisher grows without limit in the API; (7) a throwing
publisher would leave state changed without the event.

---

## Entry 4 — Fix prompt

**Date:** 2026-12-21

**Prompt (condensed):** Fix 1 (scan after the rejection checks, plus a test that a rejected enroll while a
promotable waiter exists changes nothing and publishes nothing), 2 (b/c/d FIFO test with a skipped waiter),
3 (start all tasks together, more learners, plus one test running enrolls and drops at the same time and
checking invariants), 5 (copy the required IDs). Switch to a normal `.sln` so it builds on a .NET 8 SDK.
**Skip** 4 (would add a test package; tests reference Core only), 6 (demo API only) and 7 (in-memory publisher
can't throw; to be covered as the outbox problem in the RabbitMQ section). Before fixing anything, run the new
tests for 2 and 3 against the broken versions (skip-to-back, no-lock x25) and show they fail; then fix and run
everything. Add the exact API smoke-test requests and responses to this log.

**What the AI did:**
- Wrote the new tests first and left the service untouched. Added: `RejectedEnroll_WhilePromotableWaiterExists_...`
  (5 cases), `Drop_SkippedWaiter_KeepsPriorityOverLaterWaiters`, `CourseDefinitionTests`, and rewrote
  `ConcurrencyTests` (start gate so all operations are released together; 200 learners / 10 seats; each scenario
  repeated 20 times; a publisher that yields inside the critical section to widen the race window; a new
  concurrent enroll + drop test; every test replays the event log against a model roster, checking capacity, no
  duplicates, "no newcomer takes a seat while someone waits" and strict FIFO promotion).
- Then fixed: scan moved after the rejection checks in `EnrollAsync`; `CourseDefinition` copies the required IDs;
  `.sln` replaces `.slnx`.

**Results, before the fix** (mutated copies in the scratchpad, project files untouched):

| Version run | Tests run | Result |
|---|---|---|
| Current code (scan first, no copy) | full suite, 47 tests | 6 failed: the 5 `RejectedEnroll_*` cases and `CourseDefinitionTests`; everything else passed |
| Skipped waiters moved to the back | full suite | `Drop_SkippedWaiter_KeepsPriorityOverLaterWaiters` failed (the only failure besides the 6 above). The old 39 tests still all passed, which is the gap the new test closes |
| No lock at all, 25 runs | `ConcurrencyTests` | `ManyLearnersEnrollingAtOnce` failed 25/25, `EnrollsAndDropsAtTheSameTime` 25/25, `SameLearnerEnrollingRepeatedlyAtOnce` 24/25 (the old tests: 17/25 runs had any failure) |

**Results, after the fix:** `dotnet build CourseEnrollment.sln`: 0 warnings, 0 errors. `dotnet test`:
47 passed, 0 failed. `ConcurrencyTests` repeated 25 times on the fixed code: 0 failing runs.

**Smoke test of the API (final build).** Run by hand against a temporary local server (`dotnet run --no-build`,
Production environment, `http://127.0.0.1:5099`), requests sent with `curl`; the server was stopped afterwards.
Seed data: course CS201, capacity 2, requires MATH101; alice, bob, carol have it, dave does not.

```text
> POST /enrollments  {"learnerId":"alice"}
< 201  {"outcome":"Enrolled","waitlistPosition":null}

> POST /enrollments  {"learnerId":"bob"}
< 201  {"outcome":"Enrolled","waitlistPosition":null}

> POST /enrollments  {"learnerId":"carol"}
< 202  {"outcome":"Waitlisted","waitlistPosition":1}

> POST /enrollments  {"learnerId":"carol"}
< 409  {"outcome":"AlreadyWaitlisted","waitlistPosition":null}

> POST /enrollments  {"learnerId":"alice"}
< 409  {"outcome":"AlreadyEnrolled","waitlistPosition":null}

> POST /enrollments  {"learnerId":"dave"}
< 422  {"outcome":"NotEligible","waitlistPosition":null}

> POST /enrollments  {"learnerId":"nobody"}
< 404  {"outcome":"NotFound","waitlistPosition":null}

> DELETE /enrollments/alice
< 200  {"outcome":"Dropped","promotedLearnerId":"carol"}

> DELETE /enrollments/alice
< 409  {"outcome":"NotEnrolled","promotedLearnerId":null}

> DELETE /enrollments/nobody
< 404  {"outcome":"NotFound","promotedLearnerId":null}

> GET /enrollment
< 200  {"capacity":2,"enrolled":["bob","carol"],"waitlist":[]}

> DELETE /enrollments/carol
< 200  {"outcome":"Dropped","promotedLearnerId":null}

> DELETE /enrollments/bob
< 200  {"outcome":"Dropped","promotedLearnerId":null}
```

Second run (fresh server, so state reset) to cover the one drop outcome the first run did not reach,
`RemovedFromWaitlist`:

```text
> POST /enrollments  {"learnerId":"alice"}
< 201  {"outcome":"Enrolled","waitlistPosition":null}

> POST /enrollments  {"learnerId":"bob"}
< 201  {"outcome":"Enrolled","waitlistPosition":null}

> POST /enrollments  {"learnerId":"carol"}
< 202  {"outcome":"Waitlisted","waitlistPosition":1}

> DELETE /enrollments/carol
< 200  {"outcome":"RemovedFromWaitlist","promotedLearnerId":null}

> GET /enrollment
< 200  {"capacity":2,"enrolled":["alice","bob"],"waitlist":[]}
```

**Known limitations (decisions by the human, not oversights):**
- **No automated test of the API / DI registrations.** Covering it needs `Microsoft.AspNetCore.Mvc.Testing`, and the
  test project is meant to reference Core only. The registrations were checked by hand (the smoke test above shows
  state persisting across requests, which a scoped/transient registration would not). Changing the service to
  `AddScoped` would not fail any automated test.
- **Demo API only:** `InMemoryEventPublisher` keeps every event for the life of the process (unbounded growth).
- **Publisher failure:** state is changed before the event is published, so a publisher that throws would leave a
  change without its event. The in-memory publisher cannot throw; the real fix (transactional outbox) goes in the
  RabbitMQ section of the design doc.

**Things to know / judgement calls:**
- `Drop` of a waitlisted or unknown learner still does not run the promotion scan, so a free seat plus a
  waiter who has regained eligibility can persist (visible in `GetSnapshotAsync`) until the next accepted
  `Enroll` or seat drop. The service has no signal that a learner's completed courses changed.
- Still no .NET 8 SDK on this machine, so the build was verified with SDK 11 (and the `.sln` generated with SDK 9),
  targeting `net8.0` and running on the installed 8.0 runtime. It has not been built on an actual 8.x SDK.
- `dotnet sln add` with several projects failed under SDK 11 ("Solution folder 'src' already contains a project
  with the filename 'Enrollment.Core.csproj'"), apparently an SDK bug. The `.sln` was regenerated with SDK 9
  through a temporary `global.json`, which was removed afterwards.
