using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace ForgePath;

/// <summary>Uses the game's active, verified market board agent and its native
/// listing/purchase functions. No remote prices, arbitrary packets or guessed UI
/// callback indices. A fresh response and exact live listing are required.</summary>
internal unsafe sealed class MarketBoard : IDisposable
{
    private readonly IMarketBoard events;
    private readonly Vendor vendor;
    private readonly IGameGui gui;
    private readonly object sync = new();
    private uint itemId, requestedQuantity;
    private bool gotOfferings, gotPurchase, sawWaiting, selectedMatch, retriedText;
    private string searchName = "";
    public string SearchStatus { get; private set; } = "Waiting to search.";
    private readonly HashSet<ulong> freshListings = [];
    private nint proxyAddress;
    private DateTime searchStarted;

    public MarketBoard(IMarketBoard events, Vendor vendor, IGameGui gui)
    {
        this.events = events; this.vendor = vendor; this.gui = gui;
        events.OfferingsReceived += OnOfferings;
        events.ItemPurchased += OnPurchased;
    }

    private void OnOfferings(IMarketBoardCurrentOfferings result)
    {
        lock (sync)
        {
            if (!selectedMatch || itemId == 0 || result.ItemListings.Count == 0 ||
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

    private AddonItemSearch* SearchAddon()
    {
        if (!vendor.MarketSearchReady) return null;
        return gui.GetAddonByName<AddonItemSearch>("ItemSearch");
    }

    public bool Search(uint item, string name, DateTime now)
    {
        var proxy = Proxy();
        if (proxy == null || proxy->WaitingForListings || item == 0 || string.IsNullOrWhiteSpace(name)) return false;
        // The next name search must start in the main board, not behind a prior
        // result overlay. Closing a verified result never submits a purchase.
        if (vendor.MarketResultReady) { vendor.CloseMarketResults(); return false; }
        var addon = SearchAddon();
        var agent = AgentItemSearch.Instance();
        if (addon == null || addon->SearchTextInput == null || agent == null || agent->IsItemPushPending || agent->IsPartialSearching) return false;
        Reset();
        lock (sync) itemId = item;
        searchName = name;
        proxyAddress = (nint)proxy;
        searchStarted = now;
        if (addon->Mode != AddonItemSearch.SearchMode.Normal) addon->SetModeFilter(AddonItemSearch.SearchMode.Normal, 0);
        addon->SearchTextInput->SetText(name);
        addon->RunSearch(true);
        SearchStatus = $"Searching for {name} in the Market Board window.";
        return true;
    }

    private static bool SubmitText(AddonItemSearch* addon, string name)
    {
        // Some client states require the text input's own change/enter events.
        // Use the installed component's typed callback, not guessed callback IDs.
        var input = addon->SearchTextInput;
        if (input == null) return false;
        var b = &input->AtkComponentInputBase;
        if (b->Callback == null || b->OwnerAddon != &addon->AtkUnitBase) return false;
        input->SetText(name);
        b->SelectionStart = b->SelectionEnd = b->CursorPos = name.Length;
        if (!b->RawString.StringPtr.HasValue || !b->EvaluatedString.StringPtr.HasValue) return false;
        b->Callback(&addon->AtkUnitBase, InputCallbackType.TextChanged, b->RawString.StringPtr, b->EvaluatedString.StringPtr, b->CallbackEventKind);
        b->Callback(&addon->AtkUnitBase, InputCallbackType.Enter, b->RawString.StringPtr, b->EvaluatedString.StringPtr, b->CallbackEventKind);
        return true;
    }

    private void SelectMatch(DateTime now, InfoProxyItemSearch* proxy)
    {
        var addon = SearchAddon();
        var agent = AgentItemSearch.Instance();
        if (addon == null || agent == null || addon->ResultsList == null || agent->IsItemPushPending || agent->IsPartialSearching ||
            now - searchStarted < TimeSpan.FromMilliseconds(900)) return;
        var list = addon->ResultsList;
        int count = list->GetItemCount();
        int index = -1;
        // Check the live agent's rendered page mapping first, then the full
        // name-match buffer when its length exactly equals the rendered list.
        if (agent->ListingPageLoaded && agent->ListingPageItemCount == count && count is > 0 and <= 100)
        {
            Span<uint> ids = stackalloc uint[count];
            for (int i = 0; i < count; i++) ids[i] = agent->ListingPageItems[i].ItemId;
            index = MarketHandoff.MatchRow(ids, count, itemId);
        }
        if (index < 0 && agent->ItemBuffer != null && agent->ItemCount == count && count is > 0 and <= 100)
            index = MarketHandoff.MatchRow(new ReadOnlySpan<uint>(agent->ItemBuffer, count), count, itemId);
        if (index >= 0 && !proxy->WaitingForListings && (list->IsItemInteractionEnabled || list->IsItemClickEnabled) && !list->GetItemDisabledState(index))
        {
            // Arm the freshness check before the UI selection can send a query.
            lock (sync) { selectedMatch = true; gotOfferings = false; freshListings.Clear(); }
            searchStarted = now;
            SearchStatus = $"Selected {searchName} (item {itemId}); waiting for live listings.";
            list->SelectItem(index, true);
            list->DispatchItemEvent(index, AtkEventType.ListItemClick);
            sawWaiting = proxy->WaitingForListings;
            return;
        }
        if (!retriedText && now - searchStarted >= TimeSpan.FromSeconds(3))
        {
            retriedText = true;
            bool submitted = SubmitText(addon, searchName);
            SearchStatus = submitted ? $"Resubmitted search for {searchName}. Waiting for exact match."
                : $"No exact item match rendered for {searchName} (item {itemId}).";
        }
    }

    public bool ResultsReady(DateTime now)
    {
        var proxy = Proxy();
        if (proxy == null || (nint)proxy != proxyAddress || itemId == 0) return false;
        if (!selectedMatch) { SelectMatch(now, proxy); return false; }
        var agent = AgentItemSearch.Instance();
        if (agent == null || proxy->SearchItemId != itemId || agent->ResultItemId != itemId || !vendor.MarketResultReady)
        { SearchStatus = $"Waiting for the verified listing window for {searchName} (item {itemId})."; return false; }
        sawWaiting |= proxy->WaitingForListings;
        if (proxy->WaitingForListings || now - searchStarted < TimeSpan.FromMilliseconds(700)) return false;
        lock (sync)
        {
            bool ready = gotOfferings || (sawWaiting && proxy->ListingCount == 0);
            if (!ready) SearchStatus = $"Waiting for a fresh server response for {searchName}.";
            return ready;
        }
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
            itemId = requestedQuantity = 0; gotOfferings = gotPurchase = sawWaiting = selectedMatch = retriedText = false; freshListings.Clear();
        }
        proxyAddress = 0;
        searchName = ""; SearchStatus = "Waiting to search.";
    }

    public void Dispose()
    {
        events.OfferingsReceived -= OnOfferings;
        events.ItemPurchased -= OnPurchased;
        Reset();
    }
}

