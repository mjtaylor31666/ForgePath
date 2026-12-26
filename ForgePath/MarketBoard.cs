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
    private bool gotOfferings, gotPurchase, selectedMatch;
    private DateTime lastOffering;
    private string searchStatusDetail = "";
    private string searchName = "";
    public string SearchStatus { get; private set; } = "Waiting to search.";
    private readonly HashSet<ulong> freshListings = [];
    private nint proxyAddress;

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
            lastOffering = DateTime.UtcNow;
            foreach (var listing in result.ItemListings) freshListings.Add(listing.ListingId);
        }
    }
    private void OnPurchased(IMarketBoardPurchase result)
    {
        lock (sync)
            if (requestedQuantity != 0 && result.CatalogId % 1_000_000 == itemId && result.ItemQuantity == requestedQuantity)
                gotPurchase = true;
    }

    private readonly MarketQueryFlow query = new();
    private InfoProxyItemSearch* Proxy()
    {
        if (!vendor.MarketReady) return null;
        var info = InfoModule.Instance();
        return info == null ? null : (InfoProxyItemSearch*)info->GetInfoProxyById(InfoProxyId.ItemSearch);
    }
    public bool Ready => vendor.MarketReady;
    public bool Confirmed { get { lock (sync) return gotPurchase; } }

    private AddonItemSearch* SearchAddon()
    {
        if (!vendor.MarketSearchReady) return null;
        return gui.GetAddonByName<AddonItemSearch>("ItemSearch");
    }

    public bool Search(uint item, string name, DateTime now)
    {
        if (!vendor.MarketReady) { SearchStatus = "Waiting for the owned Market Board interface."; return false; }
        if (item == 0 || string.IsNullOrWhiteSpace(name)) { SearchStatus = "Invalid market material ID or name."; return false; }
        if (vendor.MarketResultReady) { vendor.CloseMarketResults(); SearchStatus = "Closing the prior listing window."; return false; }
        var proxy = Proxy();
        if (proxy == null) { SearchStatus = "Market Board info proxy not available yet."; return false; }
        var addon = SearchAddon();
        if (addon == null) { SearchStatus = "Waiting for the Market Board main search window."; return false; }
        // WaitingForListings and IsPartialSearching can already be set when
        // an empty board first opens. They are diagnostics, not a readiness gate.
        Reset();
        lock (sync) itemId = item;
        searchName = name;
        proxyAddress = (nint)proxy;
        query.Begin(now);
        searchStatusDetail = "";
        SetSearchText(addon, name);
        SearchStatus = $"Entering {name} (item {item}) in Market Board search.";
        return true;
    }

    private static bool SetSearchText(AddonItemSearch* addon, string name)
    {
        if (addon->Mode != AddonItemSearch.SearchMode.Normal) addon->SetModeFilter(AddonItemSearch.SearchMode.Normal, 0);
        var input = addon->SearchTextInput;
        if (input == null) return false;
        var b = &input->AtkComponentInputBase;
        var owner = b->AtkComponentBase.OwnerNode;
        var collision = b->CollisionNode;
        var node = collision != null ? &collision->AtkResNode : owner != null ? &owner->AtkResNode : null;
        if (node != null)
        {
            addon->AtkUnitBase.Focus();
            addon->AtkUnitBase.SetFocusNode(node, true);
            addon->AtkUnitBase.SetComponentFocusNode(&b->AtkComponentBase);
            var stage = AtkStage.Instance();
            if (stage != null && stage->AtkInputManager != null)
                stage->AtkInputManager->SetFocus(node, &addon->AtkUnitBase, 0);
        }
        input->SetText(name);
        b->SelectionStart = b->SelectionEnd = b->CursorPos = name.Length;
        // Mirror the widget's value to the documented search strings. Some
        // client modes read these during RunSearch rather than the widget.
        addon->SearchText.SetString(name);
        addon->SearchText2.SetString(name);
        if (b->Callback != null && b->OwnerAddon == &addon->AtkUnitBase &&
            b->RawString.StringPtr.HasValue && b->EvaluatedString.StringPtr.HasValue)
            b->Callback(&addon->AtkUnitBase, InputCallbackType.TextChanged, b->RawString.StringPtr, b->EvaluatedString.StringPtr, b->CallbackEventKind);
        return true;
    }

    private int FindExactRow(AddonItemSearch* addon, AgentItemSearch* agent)
    {
        if (addon == null || agent == null || addon->ResultsList == null) return -1;
        var list = addon->ResultsList;
        int count = list->GetItemCount();
        if (count is < 1 or > 100) return -1;
        int index = -1;
        if (agent->ListingPageLoaded && agent->ListingPageItemCount == count)
        {
            Span<uint> ids = stackalloc uint[count];
            for (int i = 0; i < count; i++) ids[i] = agent->ListingPageItems[i].ItemId;
            index = MarketHandoff.MatchRow(ids, count, itemId);
        }
        if (index < 0 && agent->ItemBuffer != null && agent->ItemCount == count)
            index = MarketHandoff.MatchRow(new ReadOnlySpan<uint>(agent->ItemBuffer, count), count, itemId);
        return index >= 0 && (list->IsItemInteractionEnabled || list->IsItemClickEnabled) && !list->GetItemDisabledState(index) ? index : -1;
    }

    private void ArmQuery()
    {
        lock (sync) { selectedMatch = true; gotOfferings = false; freshListings.Clear(); lastOffering = DateTime.MinValue; }
    }

    private void RequestExact(InfoProxyItemSearch* proxy)
    {
        // The normal client request is a bounded fallback from a verified board.
        // Do not modify waiting flags or fabricate packets. The fresh server
        // offering event and exact listing IDs remain mandatory for purchases.
        ArmQuery();
        proxy->ClearListData();
        proxy->SearchItemId = itemId;
        var accepted = proxy->RequestData();
        SearchStatus = accepted ? $"Requesting exact item {searchName} (#{itemId}) from the Market Board."
            : $"Game declined the exact listing request for {searchName} (#{itemId}).";
        searchStatusDetail = SearchStatus;
    }

    public bool ResultsReady(DateTime now)
    {
        var proxy = Proxy();
        if (proxy == null || (nint)proxy != proxyAddress || itemId == 0)
        { SearchStatus = "Market Board interface or listing proxy no longer verified."; return false; }
        bool fresh, quiet;
        lock (sync)
        {
            fresh = gotOfferings && proxy->SearchItemId == itemId;
            quiet = fresh && now - lastOffering >= TimeSpan.FromMilliseconds(900);
        }
        var addon = SearchAddon();
        var agent = AgentItemSearch.Instance();
        int index = FindExactRow(addon, agent);
        var action = query.Next(now, vendor.MarketReady, addon != null && addon->SearchTextInput != null,
            index >= 0, fresh, quiet);
        switch (action)
        {
            case MarketQueryAction.SubmitName:
                if (addon == null) break;
                // SetText/change and submit occur on separate ticks so the client
                // has a chance to process the text and enable the Search button.
                addon->RunSearch(false);
                SearchStatus = $"Submitted Market Board search for {searchName} (#{itemId}).";
                searchStatusDetail = SearchStatus;
                break;
            case MarketQueryAction.SelectExactRow:
                if (addon == null || addon->ResultsList == null || index < 0) break;
                ArmQuery();
                addon->ResultsList->SelectItem(index, false);
                addon->ResultsList->DispatchItemEvent(index, AtkEventType.ListItemClick);
                SearchStatus = $"Selected {searchName} (#{itemId}); waiting for fresh listings.";
                searchStatusDetail = SearchStatus;
                break;
            case MarketQueryAction.RequestExactItem:
                RequestExact(proxy);
                break;
            case MarketQueryAction.ReadOffers:
                // An actual fresh listing packet, not an unreliable native flag,
                // proves the request completed. Reject mixed/stale native rows.
                if (proxy->ListingCount is > 0 and <= 100)
                {
                    lock (sync)
                    {
                        bool anyFresh = false;
                        for (int i = 0; i < proxy->ListingCount; i++)
                        {
                            var row = proxy->Listings[i];
                            if (row.ItemId != itemId) { SearchStatus = "Waiting for the exact server listings to populate the client."; return false; }
                            anyFresh |= freshListings.Contains(row.ListingId);
                        }
                        if (!anyFresh) { SearchStatus = "Waiting for server-confirmed listings to populate the client."; return false; }
                    }
                    SearchStatus = $"Verified live listings for {searchName} ({proxy->ListingCount} client rows).";
                    return true;
                }
                break;
        }
        if (action == MarketQueryAction.Wait && !fresh)
            SearchStatus = $"{(string.IsNullOrEmpty(searchStatusDetail) ? $"Searching for {searchName}." : searchStatusDetail)} (waiting={proxy->WaitingForListings}, rows={proxy->ListingCount}, request={proxy->CurrentRequestId})";
        return false;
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
        if (proxy == null || proxy->ListingCount > 100 || proxy->SearchItemId != itemId) return false;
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
            itemId = requestedQuantity = 0; gotOfferings = gotPurchase = selectedMatch = false; freshListings.Clear(); lastOffering = DateTime.MinValue;
        }
        proxyAddress = 0;
        searchName = ""; searchStatusDetail = ""; SearchStatus = "Waiting to search.";
    }

    public void Dispose()
    {
        events.OfferingsReceived -= OnOfferings;
        events.ItemPurchased -= OnPurchased;
        Reset();
    }
}

