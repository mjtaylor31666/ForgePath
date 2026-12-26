using System.Numerics;

namespace ForgePath;

public sealed record ShopOffer(uint ItemId, uint NpcId, uint ShopId, uint Territory, Vector3? Position,
    string NpcName, string ShopName, uint Price);
public sealed record ShopTeleport(uint AetheryteId, byte SubIndex, uint Territory, uint Cost);
public sealed record ShopRoute(ShopOffer Offer, ShopTeleport? Teleport, float Distance, bool Lifestream = false);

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
}

