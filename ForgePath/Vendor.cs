using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace ForgePath;

internal unsafe sealed class Vendor(
    GameData data, Configuration config, IClientState client,
    IObjectTable objects, ITargetManager targets, IGameGui gui)
{
    public const string Name = "Smydhaemr";
    public bool OpenedByUs { get; private set; }
    private uint openedTarget;
    private nint openedHandler;
    public ShopRoute? Route { get; private set; }
    public string CurrentName => Route?.Offer.NpcName ?? Name;
    public uint Zone => Route?.Offer.Territory ?? (config.HasVendorPosition ? config.VendorTerritory : data.VendorZone);
    public Vector3? Position => Find()?.Position ?? Route?.Offer.Position ??
        (Route == null ? (config.HasVendorPosition ? config.VendorPosition : data.VendorPosition) : null);
    private bool clickedMenu;

    public IGameObject? Find() => Route is { } route ? FindNpc(route.Offer.NpcId) : objects.FirstOrDefault(IsSupplier);
    private IGameObject? FindNpc(uint id) => objects.FirstOrDefault(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && o.BaseId == id);
    private bool IsSupplier(IGameObject obj) => obj.ObjectKind == ObjectKind.EventNpc && obj.IsTargetable
         && (data.VendorId != 0 ? obj.BaseId == data.VendorId : obj.Name.TextValue.Equals(Name, StringComparison.OrdinalIgnoreCase));
    private bool IsExpected(IGameObject obj) => Route != null
        ? obj.ObjectKind == ObjectKind.EventNpc && obj.BaseId == Route.Offer.NpcId && obj.IsTargetable
        : IsSupplier(obj);

    public ShopRoute? FindRoute(uint itemId, HashSet<(uint Item, uint Npc, uint Shop, uint Zone)> rejected,
        IReadOnlyList<ShopTeleport> teleports, bool lifestream, long budget)
    {
        return ShopSelection.Choose(FindRoutes(itemId, rejected, teleports, lifestream, budget), budget, config.MaxUnitPrice);
    }

    public IReadOnlyList<ShopRoute> FindRoutes(uint itemId, HashSet<(uint Item, uint Npc, uint Shop, uint Zone)> rejected,
        IReadOnlyList<ShopTeleport> teleports, bool lifestream, long budget)
    {
        if (budget <= 0 || !config.AutoBuy || objects.LocalPlayer is not { } player) return [];
        var currentZone = (uint)client.TerritoryType;
        var routes = new List<ShopRoute>();
        var offers = data.Shops.Offers(itemId);
        foreach (var source in offers)
        {
            var offer = source;
            if (offer.Territory == currentZone || offer.Territory == 0)
            {
                var live = FindNpc(offer.NpcId);
                if (live != null) offer = offer with { Territory = currentZone, Position = live.Position };
            }
            if (offer.Territory == 0 || offer.Position == null ||
                rejected.Contains((itemId, offer.NpcId, offer.ShopId, offer.Territory))) continue;
            if (offer.Territory == currentZone)
                routes.Add(new(offer, null, Vector3.Distance(player.Position, offer.Position.Value)));
            else
            {
                var tp = teleports.Where(t => t.Territory == offer.Territory && t.Cost <= config.MaxShopTeleportFee)
                    .OrderBy(t => t.Cost).FirstOrDefault();
                if (tp != null) routes.Add(new(offer, tp, float.MaxValue));
                else if (lifestream && offer.Territory == 128) routes.Add(new(offer, null, float.MaxValue, true));
            }
        }
        // Preserve the verified guild path as a fallback if sheet mapping lacks a location.
        if (offers.Count == 0 && data.VendorItems.Contains(itemId) &&
            !rejected.Contains((itemId, data.VendorId, 0, data.VendorZone)))
        {
            uint zone = config.HasVendorPosition ? config.VendorTerritory : data.VendorZone;
            Vector3? position = config.HasVendorPosition ? config.VendorPosition : data.VendorPosition;
            var guild = objects.FirstOrDefault(IsSupplier);
            if (guild != null) { zone = currentZone; position = guild.Position; }
            if (position != null && (zone == currentZone || (lifestream && zone == 128)))
            {
                var offer = new ShopOffer(itemId, data.VendorId, 0, zone, position, Name, "", 1);
                routes.Add(new(offer, null, zone == currentZone ? Vector3.Distance(player.Position, position.Value) : float.MaxValue, zone != currentZone));
            }
        }
        return routes;
    }
    public void Select(ShopRoute route) { Close(); Route = route; }
    public void ClearRoute() { Close(); Route = null; }

    public bool Capture()
    {
        var npc = objects.FirstOrDefault(IsSupplier);
        if (npc == null) return false;
        config.VendorTerritory = client.TerritoryType;
        config.VendorX = npc.Position.X; config.VendorY = npc.Position.Y; config.VendorZ = npc.Position.Z;
        return true;
    }

    public bool InRange => Find() is { } npc && objects.LocalPlayer is { } p &&
        Vector3.Distance(npc.Position, p.Position) <= 4.0f;

    private AtkUnitBase* ShopAddon => gui.GetAddonByName<AtkUnitBase>("Shop");
    public bool ShopVisible => ShopAddon != null && ShopAddon->IsVisible && ShopAddon->IsReady;
    private bool MenuVisible(string name)
    {
        var addon = gui.GetAddonByName<AtkUnitBase>(name);
        return addon != null && addon->IsVisible;
    }
    private bool OwnedTarget => OpenedByUs && targets.Target is { } target &&
        IsExpected(target) && target.BaseId == openedTarget && InRange;
    public void SelectKnownShopMenu()
    {
        if (clickedMenu || !OwnedTarget || ShopVisible || Route?.Offer.ShopName is not { Length: > 0 } label) return;
        var icon = gui.GetAddonByName<AddonSelectIconString>("SelectIconString");
        if (icon != null && icon->AtkUnitBase.IsVisible && icon->AtkUnitBase.IsReady)
        { SelectLabel(&icon->AtkUnitBase, &icon->PopupMenu.PopupMenu, label); return; }
        var plain = gui.GetAddonByName<AddonSelectString>("SelectString");
        if (plain != null && plain->AtkUnitBase.IsVisible && plain->AtkUnitBase.IsReady)
            SelectLabel(&plain->AtkUnitBase, &plain->PopupMenu.PopupMenu, label);
    }
    private void SelectLabel(AtkUnitBase* addon, PopupMenu* popup, string label)
    {
        if (popup->EntryNames == null || popup->EntryCount is < 1 or > 100) return;
        int match = -1;
        for (int i = 0; i < popup->EntryCount; i++)
        {
            var ptr = popup->EntryNames[i].Value;
            if (ptr == null) continue;
            var text = MemoryHelper.ReadSeStringNullTerminated((nint)ptr).TextValue.Trim();
            if (!string.Equals(text, label.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (match >= 0) return; // ambiguous, don't choose
            match = i;
        }
        if (match >= 0) { clickedMenu = true; addon->FireCallbackInt(match); }
    }

    public void Interact()
    {
        if (ShopVisible || MenuVisible("SelectString") || MenuVisible("SelectIconString")) throw new InvalidOperationException("Close the already-open shop or dialogue before ForgePath buys.");
        var npc = Find();
        if (npc == null || !InRange) throw new InvalidOperationException("Selected vendor is not within interaction range.");
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null) throw new InvalidOperationException("Target system unavailable.");
        targets.Target = npc;
        openedTarget = npc.BaseId;
        openedHandler = 0;
        OpenedByUs = true;
        clickedMenu = false;
        targetSystem->InteractWithObject((NativeObject*)npc.Address);
    }

    private ShopEventHandler* Handler()
    {
        if (!OwnedTarget || !ShopVisible) return null;
        var proxy = ShopEventHandler.AgentProxy.Instance();
        if (proxy == null || proxy->Handler == null) return null;
        var handler = proxy->Handler;
        if (Route?.Offer.ShopId is > 0 && handler->EventHandler.Info.EventId.Id != Route.Offer.ShopId) return null;
        if (openedHandler != 0 && openedHandler != (nint)handler) return null;
        openedHandler = (nint)handler;
        if (handler->ItemsCount <= 0 || handler->ItemsCount > 60 || handler->VisibleItemsCount > 60 ||
            handler->VisibleItemsCount <= 0 || handler->CurrentMode != 1 || handler->BuybackTabActive) return null;
        return handler;
    }

    public bool Ready => Handler() != null;
    public bool TransactionPending
    {
        get
        {
            var h = Handler();
            return h != null && (h->WaitingForTransactionToFinish || h->StartingBuy);
        }
    }

    /// <summary>Buy the exact live-visible item ID only. No market board, no buyback, no speculative callbacks.</summary>
    public BuyResult Buy(uint itemId, int count, long remainingBudget, int maxUnitPrice, uint gil)
    {
        var h = Handler();
        if (h == null) return new(false, false, 0, "NPC gil shop is not verified.");
        if (h->WaitingForTransactionToFinish || h->StartingBuy) return new(false, true, 0, "Waiting for prior transaction.");
        for (int i = 0; i < h->VisibleItemsCount; i++)
        {
            int real = h->VisibleItems[i];
            if (real < 0 || real >= h->ItemsCount) continue;
            var item = h->Items[real];
            if (item.ItemId != itemId || item.IsHQ) continue;
            int amount = Math.Clamp(count, 1, Math.Min(99, Math.Max(1, item.StackSize)));
            long cost = (long)item.PriceBuy * amount;
            if (item.PriceBuy <= 0 || item.PriceBuy > maxUnitPrice || cost > remainingBudget || cost > gil)
                return new(false, false, 0, "Purchase exceeds session budget, unit price limit or available gil.");
            h->BuyItemIndex = real;
            h->ExecuteBuy(amount);
            return new(true, false, cost, $"Requested {amount} units for {cost} gil.", Quantity: amount);
        }
        return new(false, false, 0, "Item is not sold in the currently visible gil shop.", true);
    }

    public void Close()
    {
        if (OwnedTarget)
        {
            if (ShopVisible) ShopAddon->Close(true);
            // Close only a dialogue opened by this vendor interaction, never a pre-existing one.
            foreach (var name in new[] { "SelectString", "SelectIconString" })
            {
                var addon = gui.GetAddonByName<AtkUnitBase>(name);
                if (addon != null && addon->IsVisible && addon->IsReady) addon->Close(true);
            }
        }
        OpenedByUs = false;
        openedTarget = 0;
        openedHandler = 0;
    }
}
internal sealed record BuyResult(bool Submitted, bool Pending, long Cost, string Message, bool NotSold = false, int Quantity = 0);
