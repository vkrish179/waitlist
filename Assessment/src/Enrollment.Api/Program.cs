using System.Text.Json.Serialization;
using Enrollment.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Seed data. There is deliberately no endpoint to create learners.
var learners = new InMemoryLearnerDirectory();
learners.Register("alice", "MATH101");   // eligible
learners.Register("bob", "MATH101");     // eligible
learners.Register("carol", "MATH101");   // eligible
learners.Register("dave");               // has not completed the prerequisite

// Everything is a singleton: the roster and its lock live inside the service instance, so a
// scoped/transient lifetime would give every request its own empty course and its own lock.
builder.Services.AddSingleton<ILearnerDirectory>(learners);
builder.Services.AddSingleton(new CourseDefinition("CS201", capacity: 2, requiredCourseIds: new[] { "MATH101" }));
builder.Services.AddSingleton<IEventPublisher, InMemoryEventPublisher>();
builder.Services.AddSingleton<ICourseEnrollmentService, CourseEnrollmentService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.MapPost("/enrollments", async (EnrollRequest request, ICourseEnrollmentService service, CancellationToken ct) =>
{
    var result = await service.EnrollAsync(request.LearnerId, ct);
    var status = result.Outcome switch
    {
        EnrollmentOutcome.Enrolled => StatusCodes.Status201Created,
        EnrollmentOutcome.Waitlisted => StatusCodes.Status202Accepted,
        EnrollmentOutcome.AlreadyEnrolled => StatusCodes.Status409Conflict,
        EnrollmentOutcome.AlreadyWaitlisted => StatusCodes.Status409Conflict,
        EnrollmentOutcome.NotEligible => StatusCodes.Status422UnprocessableEntity,
        EnrollmentOutcome.NotFound => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status500InternalServerError
    };
    return Results.Json(result, statusCode: status);
});

app.MapDelete("/enrollments/{learnerId}", async (string learnerId, ICourseEnrollmentService service, CancellationToken ct) =>
{
    var result = await service.DropAsync(learnerId, ct);
    var status = result.Outcome switch
    {
        DropOutcome.Dropped => StatusCodes.Status200OK,
        DropOutcome.RemovedFromWaitlist => StatusCodes.Status200OK,
        DropOutcome.NotEnrolled => StatusCodes.Status409Conflict,
        DropOutcome.NotFound => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status500InternalServerError
    };
    return Results.Json(result, statusCode: status);
});

app.MapGet("/enrollment", async (ICourseEnrollmentService service, CancellationToken ct) =>
    Results.Ok(await service.GetSnapshotAsync(ct)));

app.Run();

public sealed record EnrollRequest(string? LearnerId);
