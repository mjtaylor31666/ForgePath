using Dalamud.Plugin;
using System.Numerics;
using System.Reflection;

namespace ForgePath;

internal sealed class Integrations(IDalamudPluginInterface pi)
{
    public bool ArtisanLoaded => Loaded("Artisan");
    public bool NavLoaded => Loaded("vnavmesh");
    public bool TravelLoaded => Loaded("Lifestream");
    public bool TravelBusy => pi.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc();
    public void Travel(string argument) => pi.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand").InvokeAction(argument);
    public void StopTravel() => pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction();
    public bool GatherLoaded => Loaded("GatherBuddyReborn") || Loaded("GatherBuddy");
    private bool Loaded(string name) => pi.InstalledPlugins.Any(p => p.InternalName.Equals(name, StringComparison.OrdinalIgnoreCase) && p.IsLoaded);

    public bool ArtisanBusy => pi.GetIpcSubscriber<bool>("Artisan.IsBusy").InvokeFunc();
    public bool ArtisanStopped => pi.GetIpcSubscriber<bool>("Artisan.GetStopRequest").InvokeFunc();
    public void Craft(uint recipeId) => pi.GetIpcSubscriber<ushort, int, object>("Artisan.CraftItem")
        .InvokeAction(checked((ushort)recipeId), 1);
    // Only used when ForgePath has issued a craft. Artisan may finish a synthesis already started.
    public void StopArtisan() => pi.GetIpcSubscriber<bool, object>("Artisan.SetEnduranceStatus").InvokeAction(false);

    public bool NavReady => pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
    public bool NavBusy => pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc()
        || pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc();
    public bool MoveNear(Vector3 target) => pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo")
        .InvokeFunc(target, false, 2.5f);
    public void StopNav() => pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction();

    // GBR currently exposes these public methods in its CraftingGatherBridge,
    // not a stable documented IPC for submitting an arbitrary gather-only list.
    // Reflect exact signatures and fail closed if the installed release differs.
    private static Type? Bridge => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType("GatherBuddy.Crafting.CraftingGatherBridge", false))
        .FirstOrDefault(t => t is not null);
    private static BindingFlags PublicStatic => BindingFlags.Public | BindingFlags.Static;
    private static MethodInfo? StartGatherMethod => Bridge?.GetMethod("CreateAndEnableGatherListOnly", PublicStatic, null,
        [typeof(string), typeof(Dictionary<uint, int>), typeof(bool)], null);
    private static MethodInfo? EndGatherMethod => Bridge?.GetMethod("DisableGatherOnly", PublicStatic, null, Type.EmptyTypes, null);
    public bool GatherCompatible => GatherLoaded && StartGatherMethod != null && EndGatherMethod != null
        && Bridge?.GetProperty("IsGatherOnlySessionActive", PublicStatic)?.PropertyType == typeof(bool);
    public bool GatherActive => Bridge?.GetProperty("IsGatherOnlySessionActive", PublicStatic)?.GetValue(null) is true;
    public bool GatherBusy
    {
        get
        {
            if (GatherActive || Bridge?.GetProperty("IsQueueActive", PublicStatic)?.GetValue(null) is true) return true;
            var t = Bridge?.Assembly.GetType("GatherBuddy.GatherBuddy");
            var auto = t?.GetProperty("AutoGather", PublicStatic)?.GetValue(null)
                ?? t?.GetField("AutoGather", PublicStatic)?.GetValue(null);
            if (auto == null) throw new InvalidOperationException("Cannot inspect GBR AutoGather state in this version.");
            return auto.GetType().GetProperty("Enabled")?.GetValue(auto) is true;
        }
    }
    public void StartGather(string listName, uint item, int inventoryTarget)
    {
        if (!GatherCompatible) throw new InvalidOperationException("GatherBuddy Reborn gather-only bridge is incompatible.");
        if (GatherBusy) throw new InvalidOperationException("GatherBuddy Reborn already has gathering or crafting work.");
        StartGatherMethod!.Invoke(null, [listName, new Dictionary<uint, int> { [item] = inventoryTarget }, false]);
        if (!GatherActive) throw new InvalidOperationException("GBR did not accept the gathering target.");
    }
    public void StopGather() => EndGatherMethod?.Invoke(null, null);
}
