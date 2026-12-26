using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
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
    public uint Zone => config.HasVendorPosition ? config.VendorTerritory : data.VendorZone;
    public Vector3? Position => Find()?.Position ?? (config.HasVendorPosition ? config.VendorPosition : data.VendorPosition);

    public IGameObject? Find() => objects.FirstOrDefault(IsSupplier);
    private bool IsSupplier(IGameObject obj) => obj.ObjectKind == ObjectKind.EventNpc && obj.IsTargetable
         && (data.VendorId != 0 ? obj.BaseId == data.VendorId : obj.Name.TextValue.Equals(Name, StringComparison.OrdinalIgnoreCase));

    public bool Capture()
    {
        var npc = Find();
        if (npc == null) return false;
        config.VendorTerritory = client.TerritoryType;
        config.VendorX = npc.Position.X; config.VendorY = npc.Position.Y; config.VendorZ = npc.Position.Z;
        return true;
    }

    public bool InRange => Find() is { } npc && objects.LocalPlayer is { } p &&
        Vector3.Distance(npc.Position, p.Position) <= 4.0f;

    private AtkUnitBase* ShopAddon => gui.GetAddonByName<AtkUnitBase>("Shop");
    public bool ShopVisible => ShopAddon != null && ShopAddon->IsVisible && ShopAddon->IsReady;

    public void Interact()
    {
        if (ShopVisible) throw new InvalidOperationException("Close the already-open shop before ForgePath buys.");
        var npc = Find();
        if (npc == null || !InRange) throw new InvalidOperationException("Guild supplier is not within interaction range.");
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null) throw new InvalidOperationException("Target system unavailable.");
        targets.Target = npc;
        openedTarget = npc.BaseId;
        openedHandler = 0;
        OpenedByUs = true;
        targetSystem->InteractWithObject((NativeObject*)npc.Address);
    }

    private ShopEventHandler* Handler()
    {
        if (!OpenedByUs || !ShopVisible || targets.Target is not { } target || !IsSupplier(target) ||
            target.BaseId != openedTarget || !InRange) return null;
        var proxy = ShopEventHandler.AgentProxy.Instance();
        if (proxy == null || proxy->Handler == null) return null;
        var handler = proxy->Handler;
        if (openedHandler != 0 && openedHandler != (nint)handler) return null;
        openedHandler = (nint)handler;
        if (handler->ItemsCount <= 0 || handler->ItemsCount > 60 || handler->VisibleItemsCount > 60 ||
            handler->VisibleItemsCount <= 0 || handler->CurrentMode != 1 || handler->BuybackTabActive) return null;
        return handler;
    }

    public bool Ready => Handler() != null;

    /// <summary>Buy the exact live-visible item ID only. No market board, no buyback, no speculative callbacks.</summary>
    public BuyResult Buy(uint itemId, int count, long remainingBudget, int maxUnitPrice, uint gil)
    {
        var h = Handler();
        if (h == null) return new(false, false, 0, "Supplier shop is not verified.");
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
            return new(true, false, cost, $"Requested {amount} units for {cost} gil.");
        }
        return new(false, false, 0, "Item is not sold in the currently visible guild shop.", true);
    }

    public void Close()
    {
        if (OpenedByUs && ShopVisible && targets.Target is { } target && IsSupplier(target) && target.BaseId == openedTarget)
            ShopAddon->Close(true);
        OpenedByUs = false;
        openedTarget = 0;
        openedHandler = 0;
    }
}
internal sealed record BuyResult(bool Submitted, bool Pending, long Cost, string Message, bool NotSold = false);
