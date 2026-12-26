namespace ForgePath;

public sealed record MarketOffer(ulong ListingId, uint ItemId, int Quantity, uint UnitPrice, uint Tax, bool HQ = false)
{
    public long Cost => (long)Quantity * UnitPrice + Math.Max((long)Tax, ((long)Quantity * UnitPrice + 19) / 20);
}

/// <summary>Choose an affordable combination of complete listings, including tax.
/// Never purchase a partial stack or a large surplus just because its unit price is cheap.</summary>
public static class MarketSelection
{
    private sealed record Plan(long Cost, MarketOffer[] Lines);
    public static IReadOnlyList<MarketOffer> Choose(IEnumerable<MarketOffer> offers, uint itemId, int missing,
        int maxExtra, long budget, int maxUnitPrice)
    {
        if (missing is <= 0 or > 9999 || budget <= 0 || maxUnitPrice <= 0) return [];
        int limit = missing + Math.Clamp(maxExtra, 0, 99);
        var plans = new Dictionary<int, Plan> { [0] = new(0, []) };
        foreach (var offer in offers.Where(x => x.ItemId == itemId && x.ListingId != 0 && x.Quantity is > 0 and <= 999 &&
            x.Quantity <= limit && x.UnitPrice > 0 && x.Cost <= (long)maxUnitPrice * x.Quantity && x.Cost <= budget)
            .DistinctBy(x => x.ListingId).Take(100))
        {
            foreach (var (qty, plan) in plans.ToArray())
            {
                int n = qty + offer.Quantity;
                long cost = plan.Cost + offer.Cost;
                if (n > limit || cost > budget) continue;
                if (!plans.TryGetValue(n, out var old) || cost < old.Cost ||
                    (cost == old.Cost && plan.Lines.Length + 1 < old.Lines.Length))
                    plans[n] = new(cost, [..plan.Lines, offer]);
            }
        }
        return plans.Where(p => p.Key >= missing).OrderBy(p => p.Value.Cost).ThenBy(p => p.Key)
            .ThenBy(p => p.Value.Lines.Length).Select(p => p.Value.Lines).FirstOrDefault() ?? [];
    }
}
