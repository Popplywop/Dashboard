namespace Dashboard.E2E;

/// <summary>Polling waits. Assertions are always "becomes true within a timeout" or "stays true for a while", never a fixed sleep.</summary>
public static class Wait
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    public static void Until(Func<bool> condition, TimeSpan timeout, string what)
    {
        var end = DateTime.UtcNow + timeout;
        while (true)
        {
            if (condition()) return;
            if (DateTime.UtcNow >= end) throw new TimeoutException($"timed out after {timeout}: {what}");
            Thread.Sleep(Poll);
        }
    }

    public static async Task UntilAsync(Func<Task<bool>> condition, TimeSpan timeout, string what)
    {
        var end = DateTime.UtcNow + timeout;
        while (true)
        {
            if (await condition()) return;
            if (DateTime.UtcNow >= end) throw new TimeoutException($"timed out after {timeout}: {what}");
            await Task.Delay(Poll);
        }
    }

    /// <summary>For negative checks ("does not switch"): the condition must hold at every poll for the whole duration.</summary>
    public static void Stays(Func<bool> condition, TimeSpan duration, string what)
    {
        var end = DateTime.UtcNow + duration;
        while (true)
        {
            if (!condition()) throw new InvalidOperationException($"did not hold for {duration}: {what}");
            if (DateTime.UtcNow >= end) return;
            Thread.Sleep(Poll);
        }
    }

    public static async Task StaysAsync(Func<Task<bool>> condition, TimeSpan duration, string what)
    {
        var end = DateTime.UtcNow + duration;
        while (true)
        {
            if (!await condition()) throw new InvalidOperationException($"did not hold for {duration}: {what}");
            if (DateTime.UtcNow >= end) return;
            await Task.Delay(Poll);
        }
    }
}
