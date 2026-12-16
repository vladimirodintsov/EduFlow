using Xunit;
using EduFlow.Domain.Enums;

namespace EduFlow.UnitTests;

public class SanityTests
{
    [Fact]
    public void LessonStatus_HasPending_ForSlotRequests()
    {
        Assert.Equal(1, (int)LessonStatus.Pending);
    }
}
