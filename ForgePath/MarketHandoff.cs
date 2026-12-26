namespace ForgePath;

public enum MarketOpenAction { Wait, Approach, Interact, Ready, TimedOut }

/// <summary>Targeting an object is not proof that its event window opened.
/// Allow full game frames to settle before retrying, and close in on foot after
/// a failed opening. Never retry once the board UI is actually visible.</summary>
public sealed class MarketHandoff
{
    public const float ArrivalDistance = 2.6f;
    public const float RetryDistance = 1.85f;
    public const float PathTolerance = 1.25f;
    public float Distance => Attempts == 0 ? ArrivalDistance : RetryDistance;
    public int Attempts { get; private set; }
    private DateTime deadline, nextAttempt;
    public void Reset() { Attempts = 0; deadline = nextAttempt = DateTime.MinValue; }
    public void Begin(DateTime now) { if (deadline == DateTime.MinValue) { deadline = now.AddSeconds(45); nextAttempt = now; } }
    public MarketOpenAction Next(DateTime now, bool ready, bool visible, bool busy, bool closeEnough)
    {
        if (ready) return MarketOpenAction.Ready;
        if (now >= deadline) return MarketOpenAction.TimedOut;
        if (visible || busy || now < nextAttempt) return MarketOpenAction.Wait;
        if (Attempts >= 3) return MarketOpenAction.TimedOut;
        if (!closeEnough) return MarketOpenAction.Approach;
        Attempts++;
        nextAttempt = now.AddSeconds(3);
        return MarketOpenAction.Interact;
    }
    public static bool Near(float distance, float limit) => float.IsFinite(distance) && distance <= limit;

    // An exact item ID must be present in a fully rendered row list. Never use
    // a name substring or an index from an earlier search.
    public static int MatchRow(ReadOnlySpan<uint> ids, int renderedCount, uint expected)
    {
        if (expected == 0 || ids.Length != renderedCount || renderedCount is < 1 or > 100) return -1;
        int match = -1;
        for (int i = 0; i < ids.Length; i++)
            if (ids[i] == expected) { if (match >= 0) return -1; match = i; }
        return match;
    }
}
