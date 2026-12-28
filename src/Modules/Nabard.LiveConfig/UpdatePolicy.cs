namespace Nabard.LiveConfig;

public enum UpdateStatus
{
    /// <summary>The player has the latest version.</summary>
    Current,
    /// <summary>A newer version exists; the player may choose "later".</summary>
    Optional,
    /// <summary>The player cannot enter until they update.</summary>
    Required
}

/// <summary>What is published in one store. Set separately for each store.</summary>
public sealed class StoreRelease
{
    public int LatestVersionCode { get; set; } = 1;
    public int MinimumVersionCode { get; set; } = 1;
    /// <summary>From this moment on, every version older than the latest must update.</summary>
    public DateTimeOffset? RequiredAfter { get; set; }
    public string? StoreUrl { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Pure rule: no clock, no storage, so it is easy to test.</summary>
public static class UpdatePolicy
{
    public static UpdateStatus Decide(int installed, StoreRelease release, DateTimeOffset now)
    {
        // A minimum above what the store offers would lock players out with nothing to install.
        var minimum = Math.Min(release.MinimumVersionCode, release.LatestVersionCode);
        if (installed < minimum) return UpdateStatus.Required;
        if (installed >= release.LatestVersionCode) return UpdateStatus.Current;
        return release.RequiredAfter is { } deadline && now >= deadline ? UpdateStatus.Required : UpdateStatus.Optional;
    }
}
