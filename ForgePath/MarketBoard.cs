using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace ForgePath;

/// <summary>Uses the game's active, verified market board agent and its native
/// listing/purchase functions. No remote prices, arbitrary packets or guessed UI
/// callback indices. A fresh response and exact live listing are required.</summary>
internal unsafe sealed class MarketBoard : IDisposable
{
    private readonly IMarketBoard events;
    private readonly Vendor vendor;
    private readonly object sync = new();
    private uint itemId, requestedQuantity;
    private bool gotOfferings, gotPurchase, sawWaiting;
    private readonly HashSet<ulong> freshListings = [];
    private nint proxyAddress;
    private DateTime searchStarted;

    public MarketBoard(IMarketBoard events, Vendor vendor)
    {
        this.events = events; this.vendor = vendor;
        events.OfferingsReceived += OnOfferings;
        events.ItemPurchased += OnPurchased;
    }

    private void OnOfferings(IMarketBoardCurrentOfferings result)
    {
        lock (sync)
        {
            if (itemId == 0 || result.ItemListings.Count == 0 ||
                result.ItemListings.Any(x => x.ItemId != itemId)) return;
            gotOfferings = true;
            foreach (var listing in result.ItemListings) freshListings.Add(listing.ListingId);
        }
    }
    private void OnPurchased(IMarketBoardPurchase result)
    {
        lock (sync)
            if (requestedQuantity != 0 && result.CatalogId % 1_000_000 == itemId && result.ItemQuantity == requestedQuantity)
                gotPurchase = true;
    }

    private InfoProxyItemSearch* Proxy()
    {
        if (!vendor.MarketReady) return null;
        var agent = AgentItemSearch.Instance();
        return agent == null ? null : agent->InfoProxyItemSearch;
    }
    public bool Ready => Proxy() != null;
    public bool Confirmed { get { lock (sync) return gotPurchase; } }

    public bool Search(uint item, DateTime now)
    {
        var proxy = Proxy();
        if (proxy == null || proxy->WaitingForListings || item == 0) return false;
        Reset();
        lock (sync) itemId = item;
        proxyAddress = (nint)proxy;
        searchStarted = now;
        proxy->ClearListData();
        proxy->SearchItemId = item;
        var agent = AgentItemSearch.Instance();
        if (agent == null || agent->InfoProxyItemSearch != proxy) { Reset(); return false; }
        agent->ResultItemId = item;
        if (!proxy->RequestData()) { Reset(); return false; }
        sawWaiting = proxy->WaitingForListings;
        return true;
    }

    public bool ResultsReady(DateTime now)
    {
        var proxy = Proxy();
        if (proxy == null || (nint)proxy != proxyAddress || proxy->SearchItemId != itemId || itemId == 0) return false;
        sawWaiting |= proxy->WaitingForListings;
        if (proxy->WaitingForListings || now - searchStarted < TimeSpan.FromMilliseconds(700)) return false;
        lock (sync) return gotOfferings || (sawWaiting && proxy->ListingCount == 0);
    }

    private static MarketOffer? Read(MarketBoardListing listing, uint expectedItem)
    {
        if (listing.ItemId != expectedItem || listing.ListingId == 0 || listing.RetainerId == 0 ||
            listing.IsMannequin || listing.IsSellingAsSet || listing.Quantity is 0 or > 999 || listing.UnitPrice == 0)
            return null;
        return new(listing.ListingId, listing.ItemId, (int)listing.Quantity, listing.UnitPrice, listing.TotalTax, listing.IsHqItem);
    }

    public IReadOnlyList<MarketOffer> Offers(DateTime now)
    {
        if (!ResultsReady(now)) return [];
        var proxy = Proxy();
        if (proxy == null || proxy->ListingCount > 100) return [];
        var list = new List<MarketOffer>();
        lock (sync)
            for (int i = 0; i < proxy->ListingCount; i++)
                if (Read(proxy->Listings[i], itemId) is { } offer && freshListings.Contains(offer.ListingId))
                    list.Add(offer);
        return list;
    }

    public bool Purchase(MarketOffer offer, DateTime now, int shortage, int maxExtra, long budget, int maxUnitPrice)
    {
        if (!ResultsReady(now) || offer.ItemId != itemId || shortage <= 0 ||
            offer.Quantity > shortage + Math.Clamp(maxExtra, 0, 99) || offer.Cost > budget ||
            offer.Cost > (long)maxUnitPrice * offer.Quantity) return false;
        var proxy = Proxy();
        if (proxy == null || proxy->ListingCount > 100 || proxy->WaitingForListings) return false;
        lock (sync)
        {
            if (!freshListings.Contains(offer.ListingId) || requestedQuantity != 0) return false;
            for (int i = 0; i < proxy->ListingCount; i++)
            {
                ref var listing = ref proxy->Listings[i];
                if (Read(listing, itemId) != offer) continue;
                fixed (MarketBoardListing* ptr = &listing)
                    if (!proxy->SetLastPurchasedItem(ptr)) return false;
                var last = proxy->LastPurchasedMarketboardItem;
                if (last.ListingId != offer.ListingId || last.RetainerId != listing.RetainerId ||
                    last.ItemId != offer.ItemId || last.Quantity != offer.Quantity || last.UnitPrice != offer.UnitPrice ||
                    last.TotalTax != offer.Tax || last.IsHqItem != offer.HQ) return false;
                // Reserve the single in-flight transaction before invoking the
                // normal client purchase action; never retry an uncertain order.
                requestedQuantity = (uint)offer.Quantity;
                gotPurchase = false;
                return proxy->SendPurchaseRequestPacket();
            }
        }
        return false;
    }

    public void Reset()
    {
        lock (sync)
        {
            itemId = requestedQuantity = 0; gotOfferings = gotPurchase = sawWaiting = false; freshListings.Clear();
        }
        proxyAddress = 0;
    }

    public void Dispose()
    {
        events.OfferingsReceived -= OnOfferings;
        events.ItemPurchased -= OnPurchased;
        Reset();
    }
}
