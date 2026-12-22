using Microsoft.Extensions.Time.Testing;

namespace GameLens.Steam.Tests;

internal static class TestTime
{
    /// <summary>
    /// Moves fake time forward in steps until the task finishes. Real time is only used to let
    /// continuations run between steps; the test never sleeps for the simulated delays.
    /// </summary>
    public static async Task<T> AdvanceUntilDone<T>(this FakeTimeProvider time, Task<T> task, TimeSpan step, int maxSteps = 500)
    {
        for (var i = 0; i < maxSteps && !task.IsCompleted; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            time.Advance(step);
        }

        return await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    /// <summary>Waits (in real time) until a condition holds, without advancing fake time.</summary>
    public static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition(), "Condition not reached in time.");
    }
}
