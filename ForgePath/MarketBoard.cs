using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace ForgePath;

/// <summary>Uses the game's active, verified market board agent and its native
/// listing and purchase UI. Exact live listing metadata and a newly opened
/// matching result window (or a fresh server receipt) are required.</summary>
internal unsafe sealed class MarketBoard : IDisposable
{
    private readonly IMarketBoard events;
    private readonly Vendor vendor;
    private readonly IGameGui gui;
    private readonly object sync = new();
    private uint itemId, requestedQuantity;
    private bool gotOfferings, gotPurchase, selectedMatch, requestObserved, requestMismatch, confirmationSent;
    private MarketOffer? pendingOffer;
    private ulong pendingRetainer;
    private DateTime visibleSince, purchaseClicked;
    private ulong visibleSignature;
    private bool visibleProof;
    public string PurchaseStatus { get; private set; } = "Waiting for listing selection.";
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
        events.PurchaseRequested += OnPurchaseRequested;
    }

    private void OnOfferings(IMarketBoardCurrentOfferings result)
    {
        lock (sync)
        {
            if (!selectedMatch || itemId == 0) return;
            // A packet may include empty/other entries; keep only the precise
            // catalog's nonzero listing IDs, never reject its valid rows.
            foreach (var listing in result.ItemListings)
            {
                if (listing.ItemId != itemId || listing.ListingId == 0) continue;
                gotOfferings = true;
                lastOffering = DateTime.UtcNow;
                freshListings.Add(listing.ListingId);
            }
        }
    }
    private void OnPurchased(IMarketBoardPurchase result)
    {
        lock (sync)
            if (requestedQuantity != 0 && result.CatalogId % 1_000_000 == itemId && result.ItemQuantity == requestedQuantity)
                gotPurchase = true;
    }

    private void OnPurchaseRequested(IMarketBoardPurchaseHandler result)
    {
        lock (sync)
        {
            if (pendingOffer is not { } offer) return;
            bool exact = result.ListingId == offer.ListingId && result.RetainerId == pendingRetainer &&
                result.CatalogId % 1_000_000 == offer.ItemId && result.ItemQuantity == offer.Quantity &&
                result.PricePerUnit == offer.UnitPrice && result.IsHq == offer.HQ &&
                (long)result.ItemQuantity * result.PricePerUnit + result.TotalTax <= offer.Cost;
            requestMismatch |= !exact;
            requestObserved |= exact;
        }
    }

    private readonly MarketQueryFlow query = new();
    private InfoProxyItemSearch* Proxy()
    {
        if (!vendor.MarketReady) return null;
        // The result window belongs to AgentItemSearch. Prefer its actual
        // listing cache over a separately resolved module pointer.
        var agent = AgentItemSearch.Instance();
        if (agent != null && agent->InfoProxyItemSearch != null) return agent->InfoProxyItemSearch;
        var info = InfoModule.Instance();
        return info == null ? null : (InfoProxyItemSearch*)info->GetInfoProxyById(InfoProxyId.ItemSearch);
    }
    public bool Ready => vendor.MarketReady;
    public bool Confirmed { get { lock (sync) return gotPurchase && !requestMismatch; } }
    public bool PurchaseMismatch { get { lock (sync) return requestMismatch; } }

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
        visibleProof = false; visibleSince = DateTime.MinValue; visibleSignature = 0;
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
        var result = ResultAddon(proxy);
        // The exact new result window is also authoritative if Dalamud's
        // offering hook missed a response. It must match the native cache
        // and remain stable across multiple game frames.
        visibleProof = query.NameSubmitted || query.QuerySent
            ? CheckVisibleResults(result, proxy, now) : false;
        if (visibleProof)
        {
            SearchStatus = $"Verified {proxy->ListingCount} live, rendered listings for {searchName}.";
            return true;
        }
        var action = query.Next(now, vendor.MarketReady, addon != null && addon->SearchTextInput != null,
            index >= 0, fresh, quiet);
        switch (action)
        {
            case MarketQueryAction.SubmitName:
                if (addon == null) break;
                // SetText/change and submit occur on separate ticks so the client
                // has a chance to process the text and enable the Search button.
                ArmQuery();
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
        if (result != null && !visibleProof)
            SearchStatus = $"Waiting for the exact rendered sale rows for {searchName} (visible {result->ListItemsCount}, native {proxy->ListingCount}, server receipt {fresh}).";
        else if (action == MarketQueryAction.Wait && !fresh)
            SearchStatus = $"{(string.IsNullOrEmpty(searchStatusDetail) ? $"Searching for {searchName}." : searchStatusDetail)} (waiting={proxy->WaitingForListings}, rows={proxy->ListingCount}, request={proxy->CurrentRequestId}, rendered={result != null})";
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
                if (Read(proxy->Listings[i], itemId) is { } offer && (visibleProof || freshListings.Contains(offer.ListingId)))
                    list.Add(offer);
        return list;
    }

    private AddonItemSearchResult* ResultAddon(InfoProxyItemSearch* proxy)
    {
        var agent = AgentItemSearch.Instance();
        if (!vendor.MarketResultReady || agent == null || agent->InfoProxyItemSearch != proxy ||
            agent->ResultItemId != itemId || proxy->SearchItemId != itemId) return null;
        return gui.GetAddonByName<AddonItemSearchResult>("ItemSearchResult");
    }

    private static bool RowMatches(AddonItemSearchResult.ResultItem row, MarketOffer offer)
        => row.Price.HasValue && row.Quantity.HasValue && row.IsHq == offer.HQ &&
           MarketPurchaseChecks.RowMatches(row.Price.ToString(), row.Quantity.ToString(),
               row.TotalPrice.HasValue ? row.TotalPrice.ToString() : "",
               row.TotalPriceWithFee.HasValue ? row.TotalPriceWithFee.ToString() : "", offer);

    private bool CheckVisibleResults(AddonItemSearchResult* result, InfoProxyItemSearch* proxy, DateTime now)
    {
        if (result == null || result->Results == null || result->ListItems == null ||
            proxy->ListingCount is 0 or > 100 || result->ListItemsCount != proxy->ListingCount ||
            result->Results->GetItemCount() != proxy->ListingCount)
        { visibleSince = DateTime.MinValue; return false; }
        ulong signature = 14695981039346656037ul;
        for (int i = 0; i < result->ListItemsCount; i++)
        {
            var row = proxy->Listings[i];
            if (row.ItemId != itemId || row.ListingId == 0 || row.Quantity == 0 || row.UnitPrice == 0)
            { visibleSince = DateTime.MinValue; return false; }
            // Check every rendered row against the native cache; do not accept
            // a stale window merely because it displays the right item name.
            var offer = new MarketOffer(row.ListingId, row.ItemId, (int)row.Quantity, row.UnitPrice, row.TotalTax, row.IsHqItem);
            if (!RowMatches(result->ListItems[i], offer))
            { visibleSince = DateTime.MinValue; return false; }
            signature = unchecked((signature ^ row.ListingId ^ ((ulong)row.UnitPrice << 32) ^ row.Quantity ^ row.TotalTax) * 1099511628211ul);
        }
        if (visibleSince == DateTime.MinValue || visibleSignature != signature)
        { visibleSignature = signature; visibleSince = now; return false; }
        return now - visibleSince >= TimeSpan.FromMilliseconds(900);
    }

    private AddonSelectYesno* Confirmation()
    {
        var addon = gui.GetAddonByName<AddonSelectYesno>("SelectYesno");
        return addon != null && addon->AtkUnitBase.IsVisible ? addon : null;
    }

    private static bool StagedMatches(LastPurchasedMarketboardItem last, MarketOffer offer, ulong retainer) =>
        last.ListingId == offer.ListingId && last.RetainerId == retainer &&
        last.ItemId % 1_000_000 == offer.ItemId && last.Quantity == offer.Quantity &&
        last.UnitPrice == offer.UnitPrice && last.IsHqItem == offer.HQ &&
        (long)last.Quantity * last.UnitPrice + last.TotalTax <= offer.Cost;

    public bool Purchase(MarketOffer offer, DateTime now, int shortage, int maxExtra, long budget, int maxUnitPrice)
    {
        if (!MarketPurchaseChecks.WithinLimits(offer, itemId, shortage, maxExtra, budget, maxUnitPrice))
        { PurchaseStatus = "Listing no longer meets the quantity, gil or unit-price limits."; return false; }
        var proxy = Proxy();
        if (proxy == null || (nint)proxy != proxyAddress || proxy->ListingCount > 100 || proxy->SearchItemId != itemId)
        { PurchaseStatus = "Waiting for the exact current listing cache."; return false; }
        if (Confirmation() != null)
        { PurchaseStatus = "A confirmation dialog is already open; close it before ForgePath selects a listing."; return false; }
        var result = ResultAddon(proxy);
        if (result == null || result->Results == null || result->ListItems == null)
        { PurchaseStatus = "Waiting for the exact Market Board sale list to become visible."; return false; }
        var list = result->Results;
        if (result->ListItemsCount != proxy->ListingCount || list->GetItemCount() != proxy->ListingCount ||
            (!list->IsItemInteractionEnabled && !list->IsItemClickEnabled))
        { PurchaseStatus = $"Waiting for the listing list to become interactive (rendered {result->ListItemsCount}, native {proxy->ListingCount})."; return false; }
        lock (sync)
        {
            if ((!visibleProof && !freshListings.Contains(offer.ListingId)) || requestedQuantity != 0)
            { PurchaseStatus = "Listing is not fresh, or another purchase is already pending."; return false; }
            for (int i = 0; i < proxy->ListingCount; i++)
            {
                var listing = proxy->Listings[i];
                if (Read(listing, itemId) != offer) continue;
                if (!RowMatches(result->ListItems[i], offer) || list->GetItemDisabledState(i))
                { PurchaseStatus = $"Listing {i + 1} is disabled or its displayed price/quantity differs from the verified listing."; return false; }
                // Do not pre-fill the LastPurchased record: the native row
                // click must select it. Arm observation before the click in
                // case the client's purchase confirmations are disabled.
                pendingOffer = offer; pendingRetainer = listing.RetainerId;
                requestedQuantity = (uint)offer.Quantity;
                gotPurchase = requestObserved = requestMismatch = confirmationSent = false;
                purchaseClicked = now;
                list->ScrollToItem((short)i);
                list->SelectItem(i, false);
                list->DispatchItemEvent(i, AtkEventType.ListItemClick);
                PurchaseStatus = $"Selected listing {i + 1}: {offer.Quantity} × {searchName} for at most {offer.Cost:N0} gil; waiting for confirmation.";
                return true;
            }
        }
        PurchaseStatus = "The chosen listing changed or sold before it could be selected.";
        return false;
    }

    public void AdvancePurchase(DateTime now, bool allowed, uint gil)
    {
        MarketOffer? offer;
        ulong retainer;
        lock (sync)
        {
            if (requestMismatch) { PurchaseStatus = "Market request did not match the selected listing. No further purchase will be sent."; return; }
            if (gotPurchase) { PurchaseStatus = "Server acknowledged purchase; waiting for inventory."; return; }
            if (requestObserved) { PurchaseStatus = "Purchase request verified; waiting for server and inventory."; return; }
            offer = pendingOffer; retainer = pendingRetainer;
        }
        if (offer == null) return;
        if (!allowed || gil < offer.Cost)
        { PurchaseStatus = "Market buying is disabled or available gil changed; confirmation withheld."; return; }
        if (confirmationSent)
        { PurchaseStatus = "Purchase confirmation submitted once; waiting for the game's response (check for an additional warning)."; return; }
        if (now - purchaseClicked < TimeSpan.FromMilliseconds(500)) return;
        var proxy = Proxy();
        var dialog = Confirmation();
        if (proxy == null || (nint)proxy != proxyAddress || proxy->SearchItemId != offer.ItemId)
        { PurchaseStatus = "Board ownership or item changed; purchase confirmation withheld."; return; }
        if (dialog == null)
        { PurchaseStatus = "Listing selected, but no purchase dialog or request appeared. Waiting without clicking again."; return; }
        if (!dialog->AtkUnitBase.IsReady || dialog->PromptText == null)
        { PurchaseStatus = "Waiting for the purchase confirmation dialog to load."; return; }
        if (!StagedMatches(proxy->LastPurchasedMarketboardItem, offer, retainer))
        { PurchaseStatus = "The confirmation does not match the selected listing's item, seller, quantity or price. No purchase sent."; return; }
        var prompt = dialog->PromptText->NodeText.ToString();
        if (!MarketPurchaseChecks.IsPurchasePrompt(prompt))
        { PurchaseStatus = $"Unrecognized confirmation: {prompt}. No automatic answer."; return; }
        if (dialog->YesButton == null || dialog->YesButton->OwnerNode == null || !dialog->YesButton->IsEnabled)
        { PurchaseStatus = "Purchase confirmation needs manual attention (Yes is disabled)."; return; }
        // The standard SelectYesno affirmative callback, only for a newly
        // opened purchase prompt after our own exact row selection.
        confirmationSent = true;
        dialog->AtkUnitBase.FireCallbackInt(0);
        PurchaseStatus = $"Confirmed {offer.Quantity} × {searchName}; waiting for the game to report the purchase.";
    }

    public void Reset()
    {
        lock (sync)
        {
            itemId = requestedQuantity = 0; gotOfferings = gotPurchase = selectedMatch = false; freshListings.Clear(); lastOffering = DateTime.MinValue;
            pendingOffer = null; pendingRetainer = 0; requestMismatch = requestObserved = confirmationSent = false;
        }
        proxyAddress = 0;
        visibleSince = purchaseClicked = DateTime.MinValue; visibleSignature = 0; visibleProof = false;
        PurchaseStatus = "Waiting for listing selection.";
        searchName = ""; searchStatusDetail = ""; SearchStatus = "Waiting to search.";
    }

    public void Dispose()
    {
        events.OfferingsReceived -= OnOfferings;
        events.ItemPurchased -= OnPurchased;
        events.PurchaseRequested -= OnPurchaseRequested;
        Reset();
    }
}

