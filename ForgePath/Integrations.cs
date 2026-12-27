using Dalamud.Plugin;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace ForgePath;

internal sealed class Integrations(IDalamudPluginInterface pi)
{
    public RetainerReachBridge Retainers { get; } = new(pi);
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

    // Artisan exposes list read/start IPC but not list creation. Match its
    // public clipboard import classes and Save(true) exactly; fail closed on
    // incompatible releases so the ordinary clipboard import remains usable.
    private static Assembly? ArtisanAssembly => AppDomain.CurrentDomain.GetAssemblies()
        .FirstOrDefault(a => a.GetType("Artisan.CraftingLists.NewCraftingList", false) != null);

    public void CreateArtisanList(string json)
    {
        if (!ArtisanLoaded || ArtisanBusy) throw new InvalidOperationException("Artisan must be loaded and idle.");
        var assembly = ArtisanAssembly ?? throw new InvalidOperationException("Artisan list types not found.");
        var listType = assembly.GetType("Artisan.CraftingLists.NewCraftingList")!;
        var functions = assembly.GetType("Artisan.CraftingLists.CraftingListFunctions");
        var setId = functions?.GetMethod("SetID", BindingFlags.Public | BindingFlags.Static, null, [listType], null);
        var save = functions?.GetMethod("Save", BindingFlags.Public | BindingFlags.Static, null, [listType, typeof(bool)], null);
        if (setId == null || save?.ReturnType != typeof(bool))
            throw new InvalidOperationException("Artisan list import signatures changed.");
        using var doc = JsonDocument.Parse(json);
        string? name = doc.RootElement.GetProperty("Name").GetString();
        var existing = pi.GetIpcSubscriber<Dictionary<int, string>>("Artisan.GetLists").InvokeFunc();
        if (existing.Values.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A list with this name already exists. Rename or remove it in Artisan, or use clipboard import.");
        var list = JsonSerializer.Deserialize(json, listType) ?? throw new InvalidOperationException("Invalid list JSON.");
        setId.Invoke(null, [list]);
        if (save.Invoke(null, [list, true]) is not true) throw new InvalidOperationException("Artisan did not save the list.");
    }

    private static object? ArtisanConfig()
    {
        var type = ArtisanAssembly?.GetType("Artisan.Artisan");
        var instance = type?.GetField("P", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        return instance == null ? null : type!.GetField("Config", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance);
    }
    public bool ArtisanRepairEnabled
    {
        get
        {
            if (!ArtisanLoaded) return false;
            try { var c = ArtisanConfig(); return c?.GetType().GetField("Repair")?.GetValue(c) is true; }
            catch { return false; }
        }
    }
    public void EnableArtisanRepair(int threshold)
    {
        if (!ArtisanLoaded || ArtisanBusy) throw new InvalidOperationException("Artisan must be loaded and idle.");
        var c = ArtisanConfig() ?? throw new InvalidOperationException("Artisan settings not found.");
        var t = c.GetType();
        var repair = t.GetField("Repair");
        var percent = t.GetField("RepairPercent");
        var stop = t.GetField("DisableEnduranceNoRepair");
        var save = t.GetMethod("Save", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        if (repair?.FieldType != typeof(bool) || percent?.FieldType != typeof(int) ||
            stop?.FieldType != typeof(bool) || save == null)
            throw new InvalidOperationException("Artisan repair setting signatures changed.");
        // Explicit button enables Artisan's standard persistent setting. Artisan
        // handles NPC/self-repair, prerequisites, and its own confirmation logic.
        repair.SetValue(c, true);
        percent.SetValue(c, Math.Clamp(threshold, 10, 100));
        stop.SetValue(c, true);
        save.Invoke(c, null);
    }

    public bool NavReady => pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
    public bool NavBusy => pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc()
        || pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc();
    public bool MoveNear(Vector3 target, bool fly = false, float tolerance = 2.5f) => pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo")
        .InvokeFunc(target, fly, tolerance);
    public Vector3? FloorPoint(Vector3 from) => pi.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor")
        .InvokeFunc(from, false, 5f);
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
    private DateTime nextGatherApiCheck;
    private bool gatherApiAvailable;
    private string? gatherRunId;
    private bool legacyRun;
    private bool PublicGatherApi
    {
        get
        {
            if (!GatherLoaded) { nextGatherApiCheck = DateTime.MinValue; gatherApiAvailable = false; return false; }
            if (DateTime.UtcNow < nextGatherApiCheck) return gatherApiAvailable;
            nextGatherApiCheck = DateTime.UtcNow.AddSeconds(5);
            try { gatherApiAvailable = pi.GetIpcSubscriber<int>("GatherBuddyReborn.Automation.ApiVersion").InvokeFunc() == 1; }
            catch { gatherApiAvailable = false; } // Older GBR versions expose only the bridge.
            return gatherApiAvailable;
        }
    }
    private bool LegacyGatherCompatible => GatherLoaded && StartGatherMethod != null && EndGatherMethod != null
        && Bridge?.GetProperty("IsGatherOnlySessionActive", PublicStatic)?.PropertyType == typeof(bool);
    public bool GatherCompatible => PublicGatherApi || LegacyGatherCompatible;
    private bool LegacyGatherActive => Bridge?.GetProperty("IsGatherOnlySessionActive", PublicStatic)?.GetValue(null) is true;
    private bool PublicRunActive()
    {
        if (gatherRunId == null || !GatherLoaded) return false;
        using var doc = JsonDocument.Parse(pi.GetIpcSubscriber<string>("GatherBuddyReborn.AutoGather.GetRunStatus").InvokeFunc());
        var value = doc.RootElement;
        return value.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True &&
            value.TryGetProperty("runId", out var id) && id.GetString() == gatherRunId;
    }
    private bool LegacyAutoGatherEnabled()
    {
        var t = Bridge?.Assembly.GetType("GatherBuddy.GatherBuddy");
        var auto = t?.GetProperty("AutoGather", PublicStatic)?.GetValue(null)
            ?? t?.GetField("AutoGather", PublicStatic)?.GetValue(null);
        if (auto == null) throw new InvalidOperationException("Cannot inspect GBR AutoGather state in this version.");
        return auto.GetType().GetProperty("Enabled")?.GetValue(auto) is true;
    }
    public bool GatherActive => gatherRunId != null ? PublicRunActive() :
        legacyRun && LegacyGatherActive && LegacyAutoGatherEnabled();
    public bool CanGatherItem(uint itemId, bool knownInGameData)
    {
        if (!PublicGatherApi) return knownInGameData;
        try { return pi.GetIpcSubscriber<uint, bool>("GatherBuddyReborn.AutoGather.CanGather").InvokeFunc(itemId); }
        catch { return knownInGameData; }
    }
    public bool GatherBusy
    {
        get
        {
            if (!GatherLoaded) return false;
            if (PublicGatherApi) return pi.GetIpcSubscriber<bool>("GatherBuddyReborn.Automation.IsBusy").InvokeFunc();
            if (!LegacyGatherCompatible) return false;
            if (LegacyGatherActive || Bridge?.GetProperty("IsQueueActive", PublicStatic)?.GetValue(null) is true) return true;
            return LegacyAutoGatherEnabled();
        }
    }
    public void StartGather(string listName, IReadOnlyDictionary<uint, int> targets)
    {
        if (targets.Count == 0 || targets.Values.Any(q => q <= 0)) throw new ArgumentException("No valid gathering targets.");
        if (!GatherCompatible) throw new InvalidOperationException("GatherBuddy Reborn gather integration is incompatible.");
        if (GatherBusy) throw new InvalidOperationException("GatherBuddy Reborn already has gathering or crafting work.");
        if (PublicGatherApi)
        {
            var payload = JsonSerializer.Serialize(new
            {
                name = listName, items = targets.Select(x => new { itemId = x.Key, quantity = x.Value }),
                exclusive = true, countRetainers = false
            });
            using var response = JsonDocument.Parse(pi.GetIpcSubscriber<string, string>("GatherBuddyReborn.AutoGather.StartList").InvokeFunc(payload));
            var result = response.RootElement;
            if (!result.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException(result.TryGetProperty("error", out var error) ? error.GetString() : "GBR rejected the list.");
            gatherRunId = result.GetProperty("runId").GetString();
            if (string.IsNullOrEmpty(gatherRunId)) throw new InvalidOperationException("GBR did not return a run ID.");
            if (result.TryGetProperty("rejected", out var rejected) && rejected.GetArrayLength() > 0)
            { StopGather(); throw new InvalidOperationException("GBR rejected one or more gathering targets."); }
            return;
        }
        legacyRun = true;
        StartGatherMethod!.Invoke(null, [listName, new Dictionary<uint, int>(targets), false]);
        if (!LegacyGatherActive) throw new InvalidOperationException("GBR did not accept the gathering targets.");
    }

    public void StopGather()
    {
        if (gatherRunId != null)
        {
            try
            {
                if (PublicRunActive()) pi.GetIpcSubscriber<bool>("GatherBuddyReborn.AutoGather.Stop").InvokeFunc();
            }
            finally { gatherRunId = null; }
        }
        if (legacyRun)
        {
            try { if (LegacyGatherActive) EndGatherMethod?.Invoke(null, null); }
            finally { legacyRun = false; }
        }
    }
}

