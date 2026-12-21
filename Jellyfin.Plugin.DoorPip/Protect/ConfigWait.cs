using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.DoorPip.Protect;

/// <summary>Waits that end early when the connection settings change.</summary>
public static class ConfigWait
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    /// <summary>Waits for the delay, or until <paramref name="current"/> no longer returns <paramref name="signature"/>.</summary>
    /// <returns>True if the settings changed.</returns>
    public static async Task<bool> UnlessChangedAsync(
        TimeSpan delay, string? signature, Func<string?> current, CancellationToken cancellationToken)
    {
        var end = delay == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow + delay;
        while (true)
        {
            if (!string.Equals(current(), signature, StringComparison.Ordinal))
            {
                return true;
            }

            var left = end - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            await Task.Delay(left < Step ? left : Step, cancellationToken).ConfigureAwait(false);
        }
    }
}
