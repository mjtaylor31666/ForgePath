namespace ForgePath;

public sealed record VendorComparison(MaterialTarget Target, uint UnitPrice);
public sealed record MarketDiscount(MaterialTarget Target, long EstimatedCost, uint VendorUnitPrice, long SpendCap)
{
    public long Saving => (long)VendorUnitPrice * Target.Missing - EstimatedCost;
}

public static class PriceComparison
{
    /// <summary>Compare actual usable stacks including a conservative buyer tax.
    /// Only choose items cheaper than buying the required units at a known NPC.
    /// A market trip must save more than its one-time teleport fee, without
    /// claiming uncertain NPC travel savings.</summary>
    public static IReadOnlyList<MarketDiscount> Cheaper(
        IEnumerable<VendorComparison> vendors, Func<uint, IReadOnlyList<MarketOffer>> quotations,
        int maxExtra, long budget, int maxUnitPrice, uint travelFee)
    {
        if (budget <= travelFee) return [];
        var discounted = new List<MarketDiscount>();
        foreach (var v in vendors.Where(v => v.UnitPrice > 0 && v.Target.Missing > 0))
        {
            long vendorCost = (long)v.UnitPrice * v.Target.Missing;
            var cart = MarketSelection.Choose(quotations(v.Target.ItemId), v.Target.ItemId,
                v.Target.Missing, maxExtra, Math.Min(budget - travelFee, vendorCost - 1), maxUnitPrice);
            if (cart.Count > 0)
                discounted.Add(new(v.Target with { Source = MaterialSource.Market }, cart.Sum(x => x.Cost), v.UnitPrice, vendorCost - 1));
        }
        var selected = new List<MarketDiscount>();
        long estimate = travelFee;
        foreach (var line in discounted.OrderByDescending(x => x.Saving).ThenBy(x => x.EstimatedCost).ThenBy(x => x.Target.ItemId))
        {
            if (line.EstimatedCost > budget - estimate) continue;
            estimate += line.EstimatedCost;
            selected.Add(line);
        }
        if (selected.Sum(x => x.Saving) <= travelFee) return [];
        // Distribute the ONE market teleport across selected savings. Each
        // line's live price must still beat its vendor total after that share.
        long feeLeft = travelFee;
        for (int i = 0; i < selected.Count; i++)
        {
            var line = selected[i];
            long share = Math.Min(feeLeft, Math.Max(0, line.Saving - 1));
            selected[i] = line with { SpendCap = line.SpendCap - share };
            feeLeft -= share;
        }
        return feeLeft == 0 ? selected : [];
    }
}
