using System.Collections;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;

namespace ForgePath;

/// <summary>Uses RetainerReach's v1 inventory IPC. Its current retrieval API is
/// not an IPC; call only the verified public batch planner and launcher.
/// Do not copy its automation, bypass its gates, or invoke game callbacks here.</summary>
internal sealed class RetainerReachBridge(IDalamudPluginInterface pi)
{
    private static readonly BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
    private Assembly? Assembly => AppDomain.CurrentDomain.GetAssemblies()
        .FirstOrDefault(a => a.GetName().Name == "RetainerReach" && a.GetType("RetainerReach.Logic.RetrieveLauncher") != null);
    public bool Loaded => pi.InstalledPlugins.Any(p => p.InternalName == "RetainerReach" && p.IsLoaded);
    private Type? Find(string suffix) => Assembly?.GetType("RetainerReach." + suffix);
    private MethodInfo? Method(string type, string name, Type result, params Type[] args)
    {
        var method = Find(type)?.GetMethod(name, PublicStatic, null, args, null);
        return method?.ReturnType == result ? method : null;
    }
    private PropertyInfo? RunningProperty => Find("Automation.RetrieveScheduler")?.GetProperty("IsRunning", PublicStatic);
    public bool Busy => RunningProperty?.GetValue(null) is true;
    public string State => Find("Automation.RetrieveScheduler")?.GetProperty("CurrentState", PublicStatic)?.GetValue(null)?.ToString() ?? "unknown";
    public string? Error => Find("Automation.RetrieveScheduler")?.GetProperty("ErrorMessage", PublicStatic)?.GetValue(null) as string;
    private MethodInfo? ReachableMethod => Method("Automation.BellFinder", "Reachable", typeof(bool));
    public bool Reachable => ReachableMethod?.Invoke(null, null) is true;
    public IGameObject? Nearest()
    {
        var method = Method("Automation.BellFinder", "Nearest", typeof(IGameObject), typeof(float).MakeByRefType());
        return method?.Invoke(null, new object[] { 0f }) as IGameObject;
    }

    private (MethodInfo Build, MethodInfo Plan, MethodInfo Submit, PropertyInfo Config, FieldInfo Targets)? Methods()
    {
        var item = Find("Model.UnifiedItem");
        var batch = Find("Model.RetrieveBatch");
        var config = Find("Configuration");
        if (item == null || batch == null || config == null) return null;
        var build = Method("Logic.UnifiedInventory", "Build", typeof(List<>).MakeGenericType(item));
        var plan = Method("Logic.RetrievePlanner", "Plan", batch,
            typeof(IReadOnlyDictionary<(uint, bool), uint>), typeof(IReadOnlyList<>).MakeGenericType(item));
        var submit = Method("Logic.RetrieveLauncher", "TrySubmit", typeof(bool), batch, config, typeof(string).MakeByRefType());
        var cfg = Find("Plugin")?.GetProperty("C", PublicStatic);
        var targets = batch.GetField("Targets", BindingFlags.Public | BindingFlags.Instance);
        if (build == null || plan == null || submit == null || cfg?.PropertyType != config ||
            targets == null || !typeof(ICollection).IsAssignableFrom(targets.FieldType) ||
            RunningProperty?.PropertyType != typeof(bool) || ReachableMethod == null ||
            Method("Automation.RetrieveScheduler", "Abort", typeof(void)) == null) return null;
        return (build, plan, submit, cfg, targets);
    }

    public bool TryInventory(ulong character, out Dictionary<(uint ItemId, bool Hq), uint> stock, out string status)
    {
        stock = [];
        try
        {
            if (!Loaded || !pi.InstalledPlugins.Any(p => p.InternalName == "InventoryTools" && p.IsLoaded))
            { status = "Enable RetainerReach and AllaganTools (InventoryTools)."; return false; }
            if (pi.GetIpcSubscriber<int>("RetainerReach.ApiVersion").InvokeFunc() != 1 || Methods() == null)
            { status = "RetainerReach inventory/retrieval API is incompatible."; return false; }
            if (!pi.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc() ||
                pi.GetIpcSubscriber<ulong>("AllaganTools.CurrentCharacter").InvokeFunc() != character || character == 0)
            { status = "AllaganTools is not ready for this character. Scan your retainers first."; return false; }
            var rows = pi.GetIpcSubscriber<Dictionary<ulong, List<(uint ItemId, bool Hq, uint Qty)>>>("RetainerReach.GetRetainerInventories").InvokeFunc();
            if (rows == null)
            { status = "No retainer inventory response."; return false; }
            foreach (var row in rows.Where(r => r.Key != character).SelectMany(r => r.Value))
            {
                if (row.ItemId == 0 || row.Qty == 0) continue;
                var key = (row.ItemId, row.Hq);
                stock[key] = checked(stock.GetValueOrDefault(key) + row.Qty);
            }
            status = rows.Count == 0 ? "No retainer item pages reported. Ensure AllaganTools has scanned every retainer." :
                $"Retainer inventory checked: {rows.Count} stocked retainer(s).";
            return true;
        }
        catch (Exception ex)
        { stock = []; status = "RetainerReach check failed: " + ex.GetBaseException().Message; return false; }
    }

    public bool Start(Dictionary<(uint ItemId, bool Hq), uint> quantities, out string reason)
    {
        reason = "RetainerReach retrieval API unavailable.";
        if (!Loaded || Methods() is not { } m || Busy) return false;
        var cfg = m.Config.GetValue(null);
        var inventory = m.Build.Invoke(null, null);
        var batch = m.Plan.Invoke(null, [quantities, inventory]);
        if (cfg == null || batch == null || m.Targets.GetValue(batch) is not ICollection targets || targets.Count == 0)
        { reason = "Retainer inventory changed or the retrieval batch is empty."; return false; }
        object?[] args = [batch, cfg, null];
        bool submitted = m.Submit.Invoke(null, args) is true;
        reason = args[2] as string ?? reason;
        return submitted;
    }

    public void Stop()
    {
        if (Loaded && Busy) Method("Automation.RetrieveScheduler", "Abort", typeof(void))?.Invoke(null, null);
    }
}
