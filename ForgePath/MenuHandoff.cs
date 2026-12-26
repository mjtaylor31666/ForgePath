namespace ForgePath;

internal enum MenuAction { Wait, Open, Ready, TimedOut }

/// <summary>Bounded, non-toggling menu requests. Require two consecutive ready
/// observations before dispatching so the game can finish loading the recipe.</summary>
internal sealed class MenuHandoff
{
    private DateTime deadline, nextOpen;
    private int readyTicks;

    public void Begin(DateTime now, TimeSpan timeout)
    {
        deadline = now + timeout;
        nextOpen = now;
        readyTicks = 0;
    }

    public MenuAction Poll(DateTime now, bool safe, bool ready)
    {
        if (now >= deadline) return MenuAction.TimedOut;
        if (!safe) { readyTicks = 0; return MenuAction.Wait; }
        if (ready) return ++readyTicks >= 2 ? MenuAction.Ready : MenuAction.Wait;
        readyTicks = 0;
        if (now < nextOpen) return MenuAction.Wait;
        nextOpen = now.AddSeconds(2);
        return MenuAction.Open;
    }
}
