using System.Numerics;

namespace ForgePath;

public sealed record ShopOffer(uint ItemId, uint NpcId, uint ShopId, uint Territory, Vector3? Position,
    string NpcName, string ShopName, uint Price, bool MarketBoard = false);
public sealed record ShopTeleport(uint AetheryteId, byte SubIndex, uint Territory, uint Cost);
public sealed record ShopRoute(ShopOffer Offer, ShopTeleport? Teleport, float Distance, bool Lifestream = false);

public sealed record ShopVisit(ShopRoute Route, IReadOnlyList<MaterialTarget> Targets, long EstimatedCost);

public static class ShopSelection
{
    // Local stores first, then total estimated cost and distance. All offers
    // must be validated against the live shop before a purchase.
    public static ShopRoute? Choose(IEnumerable<ShopRoute> routes, long budget, int priceLimit) =>
        routes.Where(r => r.Offer.Price > 0 && r.Offer.Price <= priceLimit &&
                (long)r.Offer.Price + (r.Teleport?.Cost ?? 0) <= budget)
            .OrderBy(r => r.Teleport != null || r.Lifestream)
            .ThenBy(r => (long)r.Offer.Price + (r.Teleport?.Cost ?? 0))
            .ThenBy(r => r.Distance).ThenBy(r => r.Offer.NpcId).ThenBy(r => r.Offer.ShopId)
            .FirstOrDefault();
    /// <summary>Plan one visit for one root recipe. Prefer the store covering the
    /// most missing material types, with local stores and cheaper visits as tie-breakers.
    /// Every line is an absolute inventory target, not an additional order quantity.</summary>
    public static ShopVisit? ChooseVisit(IEnumerable<MaterialTarget> targets, IEnumerable<ShopRoute> routes,
        long budget, int priceLimit, Func<uint, int> count)
    {
        var needs = targets.Where(t => t.Source == MaterialSource.Vendor)
            .GroupBy(t => t.ItemId).Select(g => g.MaxBy(t => t.Target)!)
            .Select(t => t with { Have = Math.Max(0, count(t.ItemId)) })
            .Select(t => t with { Missing = Math.Max(0, t.Target - t.Have) })
            .Where(t => t.Missing > 0).ToDictionary(t => t.ItemId);
        var visits = new List<ShopVisit>();
        foreach (var group in routes.Where(r => needs.ContainsKey(r.Offer.ItemId) &&
                    r.Offer.Price > 0 && r.Offer.Price <= priceLimit)
                .GroupBy(r => (r.Offer.NpcId, r.Offer.ShopId, r.Offer.Territory)))
        {
            var lines = group.GroupBy(r => r.Offer.ItemId)
                .Select(g => g.OrderBy(r => (long)r.Offer.Price + (r.Teleport?.Cost ?? 0))
                    .ThenBy(r => r.Distance).First())
                .Select(r => (Route: r, Target: needs[r.Offer.ItemId],
                    Cost: (long)r.Offer.Price * needs[r.Offer.ItemId].Missing))
                .OrderBy(x => x.Cost).ThenBy(x => x.Target.ItemId).ToArray();
            var route = lines[0].Route;
            long cost = route.Teleport?.Cost ?? 0;
            var selected = new List<MaterialTarget>();
            foreach (var line in lines)
            {
                if (line.Cost > budget - cost) continue;
                cost += line.Cost;
                selected.Add(line.Target);
            }
            if (selected.Count > 0)
                visits.Add(new(route, selected, cost));
        }
        return visits.OrderByDescending(v => v.Targets.Count)
            .ThenBy(v => v.Route.Teleport != null || v.Route.Lifestream)
            .ThenBy(v => v.EstimatedCost).ThenBy(v => v.Route.Distance)
            .ThenBy(v => v.Route.Offer.NpcId).ThenBy(v => v.Route.Offer.ShopId)
            .ThenBy(v => v.Route.Offer.Territory).FirstOrDefault();
    }
}

