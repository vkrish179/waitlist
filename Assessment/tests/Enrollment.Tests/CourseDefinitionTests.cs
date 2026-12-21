using Enrollment.Core;

namespace Enrollment.Tests;

public class CourseDefinitionTests
{
    [Fact]
    public void RequiredCourseIds_AreCopied_SoChangingTheSourceLaterHasNoEffect()
    {
        var source = new[] { "MATH101" };
        var course = new CourseDefinition("CS201", 1, source);

        source[0] = "SOMETHING-ELSE";

        var learner = new Learner("a", new HashSet<string> { "MATH101" });
        Assert.True(course.IsEligible(learner));
        Assert.Equal(new[] { "MATH101" }, course.RequiredCourseIds);
    }
}
