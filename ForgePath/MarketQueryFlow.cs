namespace ForgePath;

public enum MarketQueryAction { Wait, SubmitName, SelectExactRow, RequestExactItem, ReadOffers }

/// <summary>Drive a verified open board without treating the native waiting/search
/// flags as a lock. Only actual server offerings permit proceeding to purchase.</summary>
public sealed class MarketQueryFlow
{
    private DateTime began, dispatched;
    public bool NameSubmitted { get; private set; }
    public bool RowSelected { get; private set; }
    public bool ExactRequested { get; private set; }
    public bool QuerySent => RowSelected || ExactRequested;
    public void Begin(DateTime now) { began = dispatched = now; NameSubmitted = RowSelected = ExactRequested = false; }
    public MarketQueryAction Next(DateTime now, bool boardReady, bool textReady, bool exactRowReady,
        bool freshOffers, bool quiet)
    {
        if (!boardReady) return MarketQueryAction.Wait;
        if (QuerySent && freshOffers) return quiet ? MarketQueryAction.ReadOffers : MarketQueryAction.Wait;
        if (ExactRequested) return MarketQueryAction.Wait;
        if (RowSelected)
        {
            if (now - dispatched < TimeSpan.FromSeconds(7)) return MarketQueryAction.Wait;
            ExactRequested = true; dispatched = now; return MarketQueryAction.RequestExactItem;
        }
        if (!NameSubmitted && textReady && now - began >= TimeSpan.FromMilliseconds(500))
        { NameSubmitted = true; dispatched = now; return MarketQueryAction.SubmitName; }
        if (NameSubmitted && exactRowReady && now - dispatched >= TimeSpan.FromMilliseconds(700))
        { RowSelected = true; dispatched = now; return MarketQueryAction.SelectExactRow; }
        if (now - began >= TimeSpan.FromSeconds(5))
        { ExactRequested = true; dispatched = now; return MarketQueryAction.RequestExactItem; }
        return MarketQueryAction.Wait;
    }
}
