# Course enrollment

Enrollment, drop and a FIFO waitlist for one course, with a prerequisite rule and domain events. .NET 8, in-memory
state, xUnit tests, and a small ASP.NET Core API on top of a service class. No database, login, payments or frontend.
No starter project was provided, so this uses the in-memory fallback. See [DESIGN.md](DESIGN.md) for how it works.

```
CourseEnrollment.sln
src/Enrollment.Core/     service, roster, events (no web dependency)
src/Enrollment.Api/      minimal API, DI registration, seed learners
tests/Enrollment.Tests/  xUnit tests (reference Core only)
AI_USE_LOG.md            log of AI-assisted steps, including API smoke-test transcripts
```

## Setup

Requires the .NET 8 SDK (projects target `net8.0`; see Limitations). From the repository root:

```
dotnet restore
dotnet build CourseEnrollment.sln
```

## Run the tests

```
dotnet test                                   # everything
dotnet test --list-tests                      # list test names

# one test class
dotnet test --filter "FullyQualifiedName~DropTests"

# one test (by name; also matches every case of a theory)
dotnet test --filter "FullyQualifiedName~Drop_SkippedWaiter_KeepsPriorityOverLaterWaiters"

# one test (exact)
dotnet test --filter "FullyQualifiedName=Enrollment.Tests.DropTests.Drop_SkippedWaiter_KeepsPriorityOverLaterWaiters"
```

The concurrency tests repeat each scenario 20 times against a fresh course, so they take a moment longer.

## Start the API

```
dotnet run --project src/Enrollment.Api --launch-profile http
```

It listens on `http://localhost:5217`, and Swagger UI is at `http://localhost:5217/swagger` (Development only).
Stop it with Ctrl+C. State resets on every start.

Seed data: course `CS201`, capacity 2, requires `MATH101`. Learners `alice`, `bob` and `carol` have completed it;
`dave` has not. There is no endpoint to create learners.

| Request | Meaning |
|---|---|
| `POST /enrollments` with `{"learnerId":"alice"}` | Enroll, or join the waitlist if full |
| `DELETE /enrollments/{learnerId}` | Drop a seat or leave the waitlist |
| `GET /enrollment` | Capacity, enrolled list, waitlist (in order) |

```
curl -X POST http://localhost:5217/enrollments -H "Content-Type: application/json" -d '{"learnerId":"alice"}'
curl -X DELETE http://localhost:5217/enrollments/alice
curl http://localhost:5217/enrollment
```

In Windows PowerShell use `curl.exe` (plain `curl` is an alias for `Invoke-WebRequest`) or the Swagger UI.
Status codes per outcome are in [DESIGN.md](DESIGN.md).

## Limitations and risks

- **The `.sln` was not built on a .NET 8 SDK.** Only SDKs 9, 10 and 11 were available where it was built. It was
  built with SDK 11 (the `.sln` itself was generated with SDK 9), targeting `net8.0` and running on the installed
  .NET 8 runtime. Please build it on an 8.x SDK before relying on it.
- **No automated test of the API or its DI registrations.** That would need `Microsoft.AspNetCore.Mvc.Testing`,
  and the test project deliberately references Core only. The singleton registrations were checked by hand
  (see `AI_USE_LOG.md`). Changing the service registration to scoped would not fail any test, and would silently
  give every request its own empty course.
- **The demo API keeps every event forever.** `InMemoryEventPublisher` is registered as the API's publisher and
  never discards events, so memory grows for as long as the process runs. It only matters for the demo.
- **A throwing publisher would leave a change without its event.** State changes first, then the event is
  published. The in-memory publisher cannot throw, so this is untested. The real fix is an outbox, covered under
  RabbitMQ in [DESIGN.md](DESIGN.md).
- **A drop of a waitlisted or unknown learner does not run the promotion scan.** If a seat is free and a waiter
  has regained eligibility, that waiter is not promoted until the next accepted enroll or seat-freeing drop.
  The service has no signal that a learner's completed courses changed, so the "no free seat with an eligible
  waiter" invariant holds after those operations, not at every moment.
- **State is in memory and per process.** A restart empties the course, and running two instances would give two
  independent courses, because the lock lives inside the instance.
- **Bad input is `NotFound` (404).** There is no separate 400 validation for blank IDs.
