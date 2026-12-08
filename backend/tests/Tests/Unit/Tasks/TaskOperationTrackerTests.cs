using System.Text.Json;
using Kaban.Worker.Features.Tasks;
using Xunit;

namespace Kaban.Tests.Unit.Tasks;

[Trait("Category", "Unit")]
public sealed class TaskOperationTrackerTests
{
    [Fact]
    public void ShouldDeadLetterNonRetryableErrorsAndExhaustedRetries()
    {
        Assert.True(TaskOperationTracker.ShouldDeadLetter(new ArgumentException(), 0));
        Assert.True(TaskOperationTracker.ShouldDeadLetter(new JsonException(), 0));
        Assert.True(TaskOperationTracker.ShouldDeadLetter(
            new InvalidOperationException(), TaskOperationTracker.MaxRetryAttempts));
        Assert.False(TaskOperationTracker.ShouldDeadLetter(
            new InvalidOperationException(), TaskOperationTracker.MaxRetryAttempts - 1));
    }
}
