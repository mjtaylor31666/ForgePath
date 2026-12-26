using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace ForgePath;

internal enum Phase { Idle, Plan, OpenLog, PrepareCraft, LeaveMenu, Navigate, OpenShop, Buy, WaitBuy, WaitGather, WaitMaterials, WaitCraft, WaitGearset, WaitTravel }
internal sealed record RecipeStatus(RecipeInfo Recipe, bool Complete, bool Eligible, string? Blocked);
internal sealed record TrainerView(int Level, bool LoggedIn, bool LogReady, int Total, int Completed,
    IReadOnlyList<RecipeStatus> Rows, bool Artisan, bool Nav, bool Gather, bool GatherCompatible,
    bool Running, bool Paused, bool Travel, string Phase, string Status, string Current, long Spent, IReadOnlyList<string> History, MaterialReport? Materials = null, int GearCondition = -1, bool ArtisanRepairEnabled = false);

internal sealed class Trainer(
    GameData data, Integrations ipc, Vendor vendor, CraftingMenu menu, Configuration config, IPlayerState player,
    IClientState client, IObjectTable objects, ICondition condition, ICommandManager commands, IPluginLog log)
{
    private readonly Dictionary<uint,string> blocked = new();
    private readonly HashSet<uint> notSold = [];
    private readonly HashSet<uint> failedGather = [];
    private readonly Dictionary<uint, int> gatherFailures = [];
    private readonly HashSet<uint> retriedCrafts = [];
    private readonly Dictionary<uint, int> gearsets = [];
    private readonly Dictionary<uint, int> waitingStock = [];
    private uint waitingZone, waitingJob;
    private bool waitingGatherAvailable, waitingVendorAvailable;
    private readonly Dictionary<uint, MaterialTarget> gatherBatch = [];
    private RecipeInfo? inspectedRecipe, lastMaterialRecipe;
    private MaterialReport? materialReport, pendingMaterialReport, waitingMaterialReport;
    private bool waitingExternalOnly;
    private readonly Dictionary<uint, bool> gatherableCache = [];
    private DateTime nextMaterialCheck;
    private int gearCondition = -1;
    private bool repairEnabled;
    private readonly List<string> history = [];
    private readonly MenuHandoff handoff = new();
    private RecipeInfo? root;
    private WorkStep? pending;
    private Phase phase;
    private ulong contentId;
    private DateTime deadline;
    private DateTime started;
    private DateTime nextTick;
    private DateTime nextScan;
    private bool ownsArtisan, ownsGather, ownsNav, ownsTravel, busySeen, singleRecipe;
    private uint travelDestination;
    private uint desiredJob;
    private int xpRepeats, beforeXp, beforeLevel;
    private bool wasComplete;
    private bool repeatRoot;
    private int before;
    private string status = "Ready to start. ForgePath will open the crafting log as needed.";
    private int level;
    private long spent;
    private IReadOnlyList<RecipeStatus> rows = [];
    public bool Running { get; private set; }
    public bool Paused { get; private set; }
    public TrainerView View { get; private set; } = new(0,false,false,0,0,[],false,false,false,false,false,false,false,"Idle","Waiting for login.","",0,[]);

    public void Initialize()
    {
        data.Load();
        Refresh();
    }
    public void CaptureSupplier()
    {
        if (vendor.Capture()) Say("Guild supplier position saved.");
        else Say("Stand near Smydhaemr in the Blacksmiths' Guild, then capture the supplier.");
        Publish();
    }
    public void RefreshNow() { nextScan = DateTime.MinValue; }
    public void InspectMaterials(uint? id)
    {
        inspectedRecipe = id is uint recipeId ? data.Recipes.FirstOrDefault(r => r.Id == recipeId) : null;
        UpdateMaterials();
        Publish();
    }
    public void PreviewNext()
    {
        if (Running) { InspectMaterials(null); return; }
        if (!data.LogReady) { Say("Open the in-game crafting log to preview recipes."); Publish(); return; }
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count, CanBuy, CanGather, CanCraft);
        var candidates = Candidates();
        inspectedRecipe = ChooseRoot(planner, candidates);
        if (inspectedRecipe == null) Say("No eligible unfinished recipes to preview.");
        materialReport = inspectedRecipe == null ? null : BuildMaterials(inspectedRecipe);
        Publish();
    }
    public void CreateArtisanList()
    {
        if (materialReport == null || materialReport.Targets.Count == 0) return;
        try
        {
            ipc.CreateArtisanList(materialReport.ArtisanClipboard());
            Say($"Added Artisan crafting list: ForgePath - {materialReport.Recipe.Name}. The list was not started.");
        }
        catch (Exception ex)
        { Say($"Artisan list API unavailable: {ex.GetBaseException().Message}. Use Copy Artisan list instead."); }
        Publish();
    }
    public void EnableArtisanRepair()
    {
        if (Running) return;
        try
        {
            ipc.EnableArtisanRepair(config.RepairThreshold);
            repairEnabled = true;
            Say("Artisan automatic repairs enabled. Repair gil/dark matter is separate from the vendor budget.");
        }
        catch (Exception ex)
        { Say($"Could not enable Artisan repairs: {ex.GetBaseException().Message}. Enable Automatic Repairs in Artisan manually."); }
        Publish();
    }
    private MaterialReport BuildMaterials(RecipeInfo recipe) =>
        new MaterialPlanner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count,
            CanBuy, CanGather, IsGatherable, CanCraft).Build(recipe);
    private void UpdateMaterials()
    {
        if (!player.IsLoaded || !client.IsLoggedIn) { materialReport = null; return; }
        if (!data.LogReady) return;
        var recipe = inspectedRecipe ?? root ?? lastMaterialRecipe;
        materialReport = recipe == null ? null : BuildMaterials(recipe);
    }
    public void Start(uint? recipeId = null)
    {
        if (Running) return;
        if (!player.IsLoaded || !client.IsLoggedIn || objects.LocalPlayer == null) { Say("Log into a character first."); return; }
        if (!ipc.ArtisanLoaded) { Say("Enable Artisan first."); return; }
        if (data.Level == 0) { Say("Unlock Blacksmith at the guild first."); return; }
        if (ipc.ArtisanBusy || ipc.ArtisanStopped) { Say("Artisan is already busy or externally stopped. Finish/resume its work first."); return; }
        Refresh();
        blocked.Clear(); notSold.Clear(); failedGather.Clear(); gatherFailures.Clear(); retriedCrafts.Clear(); gearsets.Clear(); gatherBatch.Clear(); history.Clear(); spent = 0; xpRepeats = 0;
        inspectedRecipe = lastMaterialRecipe = null; materialReport = pendingMaterialReport = waitingMaterialReport = null;
        gatherableCache.Clear();
        root = recipeId is uint id ? data.Recipes.FirstOrDefault(r => r.Id == id) : null;
        singleRecipe = recipeId.HasValue;
        if (singleRecipe && (root == null || data.Complete(root.Id) || (View.LogReady && !data.Eligible(root))))
        { root = null; Say("Select an unlocked, unfinished recipe."); return; }
        repeatRoot = false;
        contentId = player.ContentId;
        Running = true; Paused = false;
        phase = Phase.Plan;
        Say("Training started. Checking live inventory and crafting log.");
        Publish();
    }
    public void Stop(string reason = "Session ended. Start a new session to reset your budget and skips.")
    {
        StopOwned();
        Running = false; Paused = false; phase = Phase.Idle; pending = null; root = null; singleRecipe = false;
        Say(reason); Publish();
    }
    public void Pause(string reason = "Paused. Resume will recheck inventory without resetting budget or skips.")
    {
        if (!Running) return;
        StopOwned();
        Running = false; Paused = true; phase = Phase.Idle; pending = null;
        Say(reason); Publish();
    }

    public void Resume()
    {
        if (!Paused || Running) return;
        if (!player.IsLoaded || !client.IsLoggedIn || objects.LocalPlayer == null || player.ContentId != contentId)
        { Stop("Cannot resume after changing characters. Start a new session."); return; }
        if (!ipc.ArtisanLoaded || ipc.ArtisanBusy || ipc.ArtisanStopped)
        { Say("Finish or resume Artisan's existing work before resuming ForgePath."); Publish(); return; }
        Refresh();
        Running = true; Paused = false; phase = Phase.Plan;
        Say("Resumed. Checking live inventory."); Publish();
    }

    public void Skip()
    {
        if (!Running || root == null) return;
        string name = root.Name;
        BlockRoot("Skipped by player.", true);
        Say($"Skipped {name}.");
        Publish();
    }
    public void ClearBlocked() { blocked.Clear(); notSold.Clear(); failedGather.Clear(); gatherFailures.Clear(); retriedCrafts.Clear(); gearsets.Clear(); gatherableCache.Clear(); if (Running && phase == Phase.WaitMaterials) waitingExternalOnly = true; Refresh(); Say("Cleared session skips and material retries."); Publish(); }

    private void Say(string message)
    {
        status = message;
        if (history.Count == 0 || !history[^1].EndsWith(message, StringComparison.Ordinal))
            history.Add($"{DateTime.Now:HH:mm:ss}  {message}");
        if (history.Count > 100) history.RemoveAt(0);
    }
    private void StopOwned()
    {
        void Try(Action action, string label)
        {
            try { action(); } catch (Exception ex) { log.Warning($"ForgePath could not stop {label}: {ex.Message}"); }
        }
        if (ownsTravel) Try(ipc.StopTravel, "Lifestream");
        if (ownsNav) Try(ipc.StopNav, "vnavmesh");
        if (ownsGather) Try(ipc.StopGather, "GatherBuddy Reborn");
        if (ownsArtisan) Try(ipc.StopArtisan, "Artisan endurance");
        Try(vendor.Close, "supplier shop");
        ownsNav = ownsGather = ownsArtisan = ownsTravel = false;
    }
    private void BlockRoot(string why, bool forceSkip = false)
    {
        StopOwned();
        if (root != null) { blocked[root.Id] = why; lastMaterialRecipe = root; }
        Say($"{root?.Name ?? "Queue"}: {why}");
        pending = null; root = null; repeatRoot = false;
        if (singleRecipe || (!config.SkipBlocked && !forceSkip)) { Running = false; phase = Phase.Idle; }
        else phase = Phase.Plan;
        nextScan = DateTime.MinValue;
    }
    private void SetPhase(Phase p, int seconds)
    {
        phase = p; started = DateTime.UtcNow; deadline = started.AddSeconds(seconds); busySeen = false;
        if (p is Phase.OpenLog or Phase.PrepareCraft) handoff.Begin(started, TimeSpan.FromSeconds(seconds));
    }

    public void Tick()
    {
        var now = DateTime.UtcNow;
        if (now < nextTick) return;
        nextTick = now.AddMilliseconds(350);
        try
        {
            if (now >= nextScan)
            {
                nextScan = now.AddSeconds(3);
                Refresh();
            }
            if (!Running) { Publish(); return; }
            if (!player.IsLoaded || !client.IsLoggedIn || player.ContentId != contentId)
            { Stop("Character logged out or changed. Automatic queue stopped."); return; }
            if (condition.Any(ConditionFlag.InCombat, ConditionFlag.BoundByDuty, ConditionFlag.OccupiedInCutSceneEvent))
            { Stop("Unsafe game state (combat, duty, or cutscene); queue stopped."); return; }
            if (condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
            {
                if (phase is not (Phase.WaitGather or Phase.WaitTravel or Phase.WaitMaterials)) { Pause("Zone transition detected. Resume after loading."); }
                return; // GBR owns zone changes while gathering.
            }
            if (objects.LocalPlayer == null) return;
            if (!ipc.ArtisanLoaded) { Stop("Artisan was unloaded."); return; }
            if (phase != Phase.WaitGather && phase != Phase.WaitCraft && phase != Phase.WaitGearset &&
                phase != Phase.WaitBuy && phase != Phase.WaitTravel && phase != Phase.OpenLog &&
                phase != Phase.PrepareCraft && phase != Phase.LeaveMenu && phase != Phase.WaitMaterials && ipc.ArtisanBusy)
            { status = "Waiting for Artisan to become idle."; Publish(); return; }

            switch (phase)
            {
                case Phase.Plan: Plan(); break;
                case Phase.OpenLog: OpenLog(now); break;
                case Phase.PrepareCraft: PrepareCraft(now); break;
                case Phase.LeaveMenu: LeaveMenu(now); break;
                case Phase.Navigate: Navigate(now); break;
                case Phase.OpenShop: OpenShop(now); break;
                case Phase.Buy: Buy(now); break;
                case Phase.WaitBuy: WaitBuy(now); break;
                case Phase.WaitGather: WaitGather(now); break;
                case Phase.WaitMaterials: WaitMaterials(now); break;
                case Phase.WaitCraft: WaitCraft(now); break;
                case Phase.WaitGearset: WaitGearset(now); break;
                case Phase.WaitTravel: WaitTravel(now); break;
            }
            Publish();
        }
        catch (Exception ex)
        {
            log.Error(ex, "ForgePath queue error");
            Stop($"Integration/game API error: {ex.GetBaseException().Message}");
        }
    }

    private bool VendorReachable => config.AutoBuy && ipc.NavLoaded &&
        (client.TerritoryType == vendor.Zone || (config.UseLifestream && ipc.TravelLoaded));
    private bool CanBuy(uint id) => VendorReachable && data.VendorItems.Contains(id) && !notSold.Contains(id);
    private bool IsGatherable(uint id)
    {
        if (gatherableCache.TryGetValue(id, out bool value)) return value;
        value = ipc.CanGatherItem(id, data.GatherItems.Contains(id));
        gatherableCache[id] = value;
        return value;
    }
    private bool CanGather(uint id) => config.AutoGather && ipc.GatherCompatible && !failedGather.Contains(id) && IsGatherable(id);
    private int ResolveGearset(uint job)
    {
        if (!gearsets.TryGetValue(job, out int result))
            gearsets[job] = result = data.ResolveGearset(job, config.GearsetFor(job));
        return result;
    }
    private bool CanCraft(RecipeInfo r) => data.Eligible(r) &&
        (r.Job == GameData.BlacksmithJob || (config.AllowOtherCrafts &&
            (data.CurrentJob == r.Job || ResolveGearset(r.Job) > 0)));
    private WorkStep PlanNext(Planner planner, RecipeInfo recipe) =>
        config.WaitForMissingMaterials ? planner.NextRecovery(recipe) : planner.Next(recipe);
    private bool MissingIngredients(RecipeInfo recipe) =>
        recipe.Ingredients.GroupBy(i => i.ItemId).Any(g => data.Count(g.Key) < g.Sum(i => i.Amount));

    private RecipeInfo[] Candidates() => data.Recipes.Where(r => r.Level >= config.MinRecipeLevel &&
        r.Level <= config.MaxRecipeLevel && !blocked.ContainsKey(r.Id) && data.Eligible(r) && !data.Complete(r.Id))
        .OrderByDescending(r => r.Level).ThenBy(r => r.Id).ToArray();

    private RecipeInfo? ChooseRoot(Planner planner, RecipeInfo[] candidates)
    {
        var first = candidates.FirstOrDefault();
        if (!config.SmartQueue || first == null) return first;
        var ranked = candidates.Where(r => r.Level >= first.Level - 5).Take(40)
            .Select(r => (Recipe: r, Step: planner.Next(r))).ToArray();
        return ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Craft).Recipe ??
            ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Buy).Recipe ??
            ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Gather).Recipe ?? first;
    }

    private void Plan()
    {
        vendor.Close();
        gearsets.Clear();
        if (!data.LogReady)
        {
            SetPhase(Phase.OpenLog, 25);
            Say("Opening the in-game Crafting Log to load recipe data.");
            return;
        }
        if (root != null && !repeatRoot && data.Complete(root.Id))
        {
            Say($"Crafting log confirmed: {root.Name}.");
            root = null;
            if (singleRecipe) { Stop("Selected recipe completed."); return; }
            nextScan = DateTime.MinValue;
        }
        if (singleRecipe && root != null && !data.Eligible(root))
        { BlockRoot("Selected recipe is not unlocked or is above your current level."); return; }
        if (!singleRecipe && !config.ContinueAt100 && data.Level >= 100)
        { Stop("Blacksmith level 100 reached! Enable 'finish log at level 100' to continue."); return; }
        if (data.EmptySlots == 0) { Pause("Inventory is full. Free a bag slot and resume."); return; }
        if (ipc.ArtisanStopped) { Stop("Artisan has an external stop request. Clear it in Artisan."); return; }
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count, CanBuy, CanGather, CanCraft);
        if (root == null)
        {
            // One first-time craft per recipe: prioritize recipes nearest current level.
            root = ChooseRoot(planner, Candidates());
            repeatRoot = false;
            if (root == null && config.RepeatForExperience && data.Level < 100 && xpRepeats < config.MaxXpRepeats)
            {
                // Only when no unblocked first-time recipe is currently eligible. Prefer runnable repeat crafts.
                root = data.Recipes.Where(r => r.Level >= config.MinRecipeLevel && r.Level <= config.MaxRecipeLevel &&
                    data.Eligible(r) && data.Complete(r.Id) && !blocked.ContainsKey(r.Id) && r.Level >= data.Level - 10)
                    .OrderByDescending(r => r.Level).ThenBy(r => r.Id)
                    .FirstOrDefault(r => planner.Next(r).Kind != StepKind.Blocked);
                repeatRoot = root != null;
            }
            if (root == null)
            {
                Stop(blocked.Count > 0
                    ? "No runnable recipes remain. Check blocked reasons and unlocks, then restart."
                    : "No eligible unfinished recipes. Unlock more recipes or enable optional repeat XP crafting.");
                return;
            }
            lastMaterialRecipe = root;
            UpdateMaterials();
            Say($"{(repeatRoot ? "XP repeat" : "Next unfinished recipe")}: {root.Name} (Lv. {root.Level}).");
        }

        pending = PlanNext(planner, root);
        pendingMaterialReport = pending.Kind is StepKind.Gather or StepKind.Blocked ? BuildMaterials(root) : null;
        if (pending.Kind == StepKind.Blocked)
        {
            if (config.WaitForMissingMaterials && pendingMaterialReport is { Targets.Count: > 0 })
            { HoldForMaterials(pending.Message); return; }
            BlockRoot(pending.Message); return;
        }
        if (pending.Kind == StepKind.Craft && pending.Recipe is { } recipe && data.CurrentJob == recipe.Job)
        {
            SetPhase(Phase.PrepareCraft, 25);
            Say($"Preparing crafting menu for {recipe.Name}.");
        }
        else
        {
            // Persist the planned non-craft step while the notebook closes.
            // Replanning here could reopen a notebook whose data has just unloaded.
            SetPhase(Phase.LeaveMenu, 25);
        }
    }

    private void LeaveMenu(DateTime now)
    {
        if (now >= deadline)
        { Pause("Could not leave the crafting or gathering stance. Check for a dialog or external task, then Resume."); return; }
        if (pending == null || root == null) { BlockRoot("Pending task lost."); return; }
        if (!LeaveCraftingMenu()) return;
        if (ipc.ArtisanStopped) { Pause("Artisan has an external stop request. Clear it, then Resume."); return; }
        switch (pending.Kind)
        {
            case StepKind.Craft:
                var recipe = pending.Recipe!;
                if (data.CurrentJob == recipe.Job) { phase = Phase.Plan; return; }
                int gearset = data.ResolveGearset(recipe.Job, config.GearsetFor(recipe.Job));
                if (gearset is < 1 or > 100)
                { Pause($"No saved {JobName(recipe.Job)} gearset found. Save one or switch manually, then resume."); return; }
                desiredJob = recipe.Job;
                commands.ProcessCommand($"/gearset change {gearset}");
                SetPhase(Phase.WaitGearset, 15);
                Say($"Switching to {JobName(recipe.Job)} gearset #{gearset}.");
                return;
            case StepKind.Buy:
                if (pending.Material is { } material && data.Count(material.ItemId) >= pending.InventoryTarget)
                { phase = Phase.Plan; return; }
                SetPhase(Phase.Navigate, 110);
                Say(pending.Message);
                return;
            case StepKind.Gather:
                if (pending.Material is not { } gather) { BlockRoot("Gather target lost."); return; }
                if (data.Count(gather.ItemId) >= pending.Quantity) { phase = Phase.Plan; return; }
                if (ipc.GatherBusy || (ipc.NavLoaded && ipc.NavBusy))
                { HoldForMaterials("Another gathering or navigation job is active. Waiting for it to finish.", true); return; }
                gatherBatch.Clear();
                // Only batch expansion if it agrees with the planner's concrete
                // next target and has no unresolved manual dependency.
                var report = pendingMaterialReport ?? BuildMaterials(root);
                var automatic = report.Targets.Where(x => x.Source == MaterialSource.Gather).ToArray();
                if (config.BatchGathering && !gatherFailures.ContainsKey(gather.ItemId) && !report.Targets.Any(x => x.Source == MaterialSource.Manual) &&
                    automatic.Any(x => x.ItemId == gather.ItemId && x.Target >= pending.Quantity))
                    foreach (var target in automatic.Where(t => !gatherFailures.ContainsKey(t.ItemId) && data.Count(t.ItemId) < t.Target))
                        gatherBatch[target.ItemId] = target;
                if (!gatherBatch.ContainsKey(gather.ItemId))
                    gatherBatch[gather.ItemId] = new(gather.ItemId, gather.Name, data.Count(gather.ItemId),
                        Math.Max(0, pending.Quantity - data.Count(gather.ItemId)), pending.Quantity, MaterialSource.Gather, true);
                try
                {
                    ownsGather = true;
                    ipc.StartGather($"ForgePath-{root.Id}-{Guid.NewGuid():N}", gatherBatch.ToDictionary(x => x.Key, x => x.Value.Target));
                    Say($"Sent {gatherBatch.Count} missing material(s) to GatherBuddy Reborn. Crafting will resume automatically.");
                    SetPhase(Phase.WaitGather, 1800);
                }
                catch (Exception ex)
                {
                    log.Warning($"GBR start failed: {ex.GetBaseException().Message}");
                    GatherFailed(ex.GetBaseException().Message);
                }
                return;
            default:
                BlockRoot("Unexpected pending task.");
                return;
        }
    }
    // A recipe log can keep the character in the preparing-to-craft stance.
    // Close it before navigation, gathering or a gearset change, then let the
    // game finish standing up. Never close an active synthesis.
    private bool LeaveCraftingMenu()
    {
        if (menu.SynthesisActive || ipc.ArtisanBusy || condition.Any(ConditionFlag.ExecutingCraftingAction))
            return false;
        if (menu.Visible)
        {
            menu.Close();
            status = "Closing the crafting menu before the next material or gearset task.";
            return false;
        }
        if (condition.Any(ConditionFlag.Crafting, ConditionFlag.PreparingToCraft,
            ConditionFlag.Gathering, ConditionFlag.OccupiedInEvent))
        {
            status = "Waiting for the character to leave the previous crafting or gathering stance.";
            return false;
        }
        return true;
    }

    private bool SafeToOpenMenu() => !ipc.ArtisanBusy && !menu.SynthesisActive &&
        !condition.Any(ConditionFlag.ExecutingCraftingAction, ConditionFlag.Gathering,
            ConditionFlag.ExecutingGatheringAction, ConditionFlag.OccupiedInEvent, ConditionFlag.Casting,
            ConditionFlag.OccupiedInQuestEvent, ConditionFlag.Unconscious);

    private void OpenLog(DateTime now)
    {
        switch (handoff.Poll(now, SafeToOpenMenu(), data.LogReady))
        {
            case MenuAction.Open: menu.Open(); break;
            case MenuAction.Ready:
                Refresh();
                phase = Phase.Plan;
                Say("Crafting log loaded. Continuing queue.");
                break;
            case MenuAction.TimedOut:
                Pause("Crafting log did not load automatically. Check for an open dialog or game restriction, then Resume.");
                break;
        }
    }

    private void PrepareCraft(DateTime now)
    {
        if (pending?.Recipe is not { } recipe) { BlockRoot("Craft target lost."); return; }
        if (ipc.ArtisanStopped) { Pause("Artisan has an external stop request. Clear it, then Resume."); return; }
        if (data.CurrentJob != recipe.Job) { phase = Phase.Plan; return; }
        // Do not let the Crafting/PreparingToCraft stance itself stall the queue.
        // A real synthesis, action animation, external job or dialog still blocks the handoff.
        switch (handoff.Poll(now, SafeToOpenMenu(), menu.ReadyFor(recipe.Id)))
        {
            case MenuAction.Open:
                menu.Open(recipe.Id);
                status = $"Opening crafting log for {recipe.Name}…";
                return;
            case MenuAction.Wait:
                return;
            case MenuAction.TimedOut:
                Pause($"Crafting menu did not become ready for {recipe.Name}. Check Artisan or an open in-game dialog, then Resume.");
                return;
            case MenuAction.Ready:
                // Player inventory/unlocks may have changed while the menu was loading.
                if (!data.Eligible(recipe) || MissingIngredients(recipe) ||
                    (root?.Id == recipe.Id && !repeatRoot && data.Complete(recipe.Id)))
                { phase = Phase.Plan; return; }
                int conditionPercent = data.GearCondition;
                if (conditionPercent >= 0 && conditionPercent < config.RepairThreshold && !ipc.ArtisanRepairEnabled)
                { Pause($"Equipped gear is at {conditionPercent}%. Enable Artisan automatic repairs or repair your gear, then Resume."); return; }
                wasComplete = data.Complete(recipe.Id);
                before = data.Count(recipe.ResultId);
                beforeXp = data.Experience; beforeLevel = data.Level;
                ownsArtisan = true; // Stop best-effort even if the IPC throws after accepting.
                ipc.Craft(recipe.Id);
                Say(pending.Message);
                SetPhase(Phase.WaitCraft, 240);
                return;
        }
    }

    private void Navigate(DateTime now)
    {
        if (client.TerritoryType != vendor.Zone)
        {
            // vnavmesh paths within a territory, not across loading screens.
            // Optional Lifestream handles the city teleport/aethernet; no world travel.
            if (!config.UseLifestream || !ipc.TravelLoaded)
            {
                Pause("Travel to Limsa Lominsa Upper Decks (The Aftcastle aethernet shard), then Resume. vnavmesh will walk to Smydhaemr.");
                return;
            }
            if (ipc.TravelBusy || ipc.NavBusy)
            { Pause("Lifestream or vnavmesh already has unrelated travel work. Finish it and resume."); return; }
            if (condition.Any(ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.OccupiedInEvent)) return;
            travelDestination = client.TerritoryType == 129 ? 128u : 129u;
            ownsTravel = true;
            ipc.Travel(travelDestination == 128 ? "Aftcastle" : "tp Limsa Lominsa");
            SetPhase(Phase.WaitTravel, 150);
            Say(travelDestination == 128 ? "Taking the Aftcastle aethernet shard." : "Teleporting to Limsa Lominsa (teleport fees are separate).");
            return;
        }
        if (vendor.InRange)
        {
            if (ownsNav) ipc.StopNav();
            ownsNav = false;
            if (vendor.Capture()) { /* capture is saved through the configuration button */ }
            vendor.Interact();
            SetPhase(Phase.OpenShop, 15);
            Say("Opening Smydhaemr's guild shop.");
            return;
        }
        if (now >= deadline) { BlockRoot("Guild supplier path timed out."); return; }
        if (!ipc.NavLoaded) { BlockRoot("vnavmesh unloaded."); return; }
        if (!ipc.NavReady) { status = "Waiting for vnavmesh to build the current map."; return; }
        if (ownsNav)
        {
            if (!ipc.NavBusy && now - started > TimeSpan.FromSeconds(4))
                BlockRoot("vnavmesh stopped before reaching the supplier. Move closer or capture the supplier position.");
            return;
        }
        if (ipc.NavBusy) { Stop("vnavmesh already has an unrelated path."); return; }
        if (condition.Any(ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.OccupiedInEvent)) return;
        if (vendor.Position is not { } position)
        { Pause("Supplier location not in game data. Stand near Smydhaemr, click Capture supplier, then Resume."); return; }
        ownsNav = true;
        if (!ipc.MoveNear(position)) { BlockRoot("vnavmesh could not start the supplier route."); return; }
        started = now;
        Say("Walking to Blacksmiths' Guild supplier with vnavmesh.");
    }
    private void OpenShop(DateTime now)
    {
        if (vendor.Ready) { SetPhase(Phase.Buy, 15); return; }
        if (now >= deadline) BlockRoot("Guild shop did not open or could not be safely identified.");
    }
    private void Buy(DateTime now)
    {
        if (pending?.Material is not { } material) { BlockRoot("No pending purchase."); return; }
        int shortage = Math.Min(99, Math.Max(0, pending.InventoryTarget - data.Count(material.ItemId)));
        if (shortage == 0) { phase = Phase.Plan; return; }
        before = data.Count(material.ItemId);
        var result = vendor.Buy(material.ItemId, shortage, Math.Max(0, config.GilBudget - spent), config.MaxUnitPrice, data.Gil);
        if (result.Pending && now < deadline) return;
        if (result.NotSold)
        {
            notSold.Add(material.ItemId); vendor.Close();
            phase = Phase.Plan; Say($"{material.Name} not listed at supplier. Trying other sources."); return;
        }
        if (!result.Submitted)
        {
            if (result.Message.Contains("budget", StringComparison.OrdinalIgnoreCase))
            {
                notSold.Add(material.ItemId);
                vendor.Close(); phase = Phase.Plan;
                Say($"{material.Name}: {result.Message} Trying other material sources.");
                return;
            }
            BlockRoot(result.Message); return;
        }
        // Reserve max submitted price immediately, even if confirmation is cancelled or delayed.
        spent += result.Cost;
        Say(result.Message);
        SetPhase(Phase.WaitBuy, 25);
    }
    private void WaitBuy(DateTime now)
    {
        if (pending?.Material is not { } item) { BlockRoot("Purchase target lost."); return; }
        if (data.Count(item.ItemId) > before)
        { vendor.Close(); Say($"Inventory confirmed purchase of {item.Name}."); phase = Phase.Plan; return; }
        if (now >= deadline) BlockRoot("Purchase did not increase inventory. Check shop confirmation, inventory and gil.");
    }
    private void HoldForMaterials(string why, bool externalOnly = false)
    {
        StopOwned();
        pending = null;
        nextMaterialCheck = DateTime.MinValue;
        phase = Phase.WaitMaterials;
        waitingExternalOnly = externalOnly;
        lastMaterialRecipe = root;
        waitingMaterialReport = data.LogReady && root != null ? BuildMaterials(root) : pendingMaterialReport;
        waitingStock.Clear();
        if (root != null)
            foreach (var id in root.Ingredients.Select(x => x.ItemId)
                .Concat(waitingMaterialReport?.Targets.Select(t => t.ItemId) ?? [])
                .Concat(waitingMaterialReport?.Crafts.SelectMany(c => c.Recipe.Ingredients.Select(i => i.ItemId).Append(c.Recipe.ResultId)) ?? [])
                .Distinct())
                waitingStock[id] = data.Count(id);
        waitingZone = client.TerritoryType;
        waitingJob = data.CurrentJob;
        waitingGatherAvailable = config.AutoGather && ipc.GatherCompatible;
        waitingVendorAvailable = VendorReachable;
        if (!externalOnly && menu.Visible && !menu.SynthesisActive && !ipc.ArtisanBusy) menu.Close();
        if (data.LogReady) UpdateMaterials();
        else if (inspectedRecipe == null && waitingMaterialReport != null) materialReport = waitingMaterialReport;
        Say(externalOnly ? why : $"{why} Open Materials for remaining requirements. ForgePath will resume when they become available.");
    }

    private void WaitMaterials(DateTime now)
    {
        if (root == null) { phase = Phase.Plan; return; }
        if (now < nextMaterialCheck) return;
        nextMaterialCheck = now.AddSeconds(3);
        if (ipc.ArtisanBusy || ipc.ArtisanStopped || menu.SynthesisActive ||
            condition.Any(ConditionFlag.Gathering, ConditionFlag.ExecutingGatheringAction, ConditionFlag.ExecutingCraftingAction,
                ConditionFlag.OccupiedInEvent, ConditionFlag.Casting) ||
            (ipc.NavLoaded && ipc.NavBusy) || (ipc.GatherCompatible && ipc.GatherBusy)) return;
        if (!repeatRoot && data.Complete(root.Id)) { phase = Phase.Plan; return; }
        if (waitingExternalOnly) { phase = Phase.Plan; return; }
        if (!data.LogReady)
        {
            // The current report has exact inventory targets from the last
            // open log. Reopen only after stock has changed to avoid a loop.
            if (waitingStock.All(x => data.Count(x.Key) == x.Value) &&
                waitingZone == client.TerritoryType && waitingJob == data.CurrentJob &&
                waitingGatherAvailable == (config.AutoGather && ipc.GatherCompatible) &&
                waitingVendorAvailable == VendorReachable && MissingIngredients(root)) return;
            phase = Phase.Plan; return;
        }
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count, CanBuy, CanGather, CanCraft);
        if (PlanNext(planner, root).Kind != StepKind.Blocked)
        {
            Say("Required materials or an available source detected. Resuming the recipe.");
            phase = Phase.Plan;
        }
    }

    private void GatherFailed(string why)
    {
        foreach (var target in gatherBatch.Values)
        {
            if (data.Count(target.ItemId) >= target.Target)
            { gatherFailures.Remove(target.ItemId); continue; }
            int failures = gatherFailures.GetValueOrDefault(target.ItemId) + 1;
            gatherFailures[target.ItemId] = failures;
            if (failures >= 2) failedGather.Add(target.ItemId);
        }
        StopOwned();
        gatherBatch.Clear();
        // Reopen the log and replan after external work settles. First retry
        // isolates failed targets; after two failures, try a craft/other source.
        HoldForMaterials($"Auto-gather interrupted: {why}. Retrying or finding another material source.", true);
        nextMaterialCheck = DateTime.UtcNow.AddSeconds(5);
    }

    private void WaitGather(DateTime now)
    {
        if (gatherBatch.Count == 0) { BlockRoot("Gathering targets lost."); return; }
        var remaining = gatherBatch.Values.Where(t => data.Count(t.ItemId) < t.Target).ToArray();
        if (remaining.Length == 0)
        {
            ipc.StopGather(); ownsGather = false;
            Say($"Gathering confirmed: all {gatherBatch.Count} material target(s) are in inventory.");
            foreach (var id in gatherBatch.Keys) gatherFailures.Remove(id);
            gatherBatch.Clear();
            nextScan = DateTime.MinValue; phase = Phase.Plan; return;
        }
        if (!ipc.GatherCompatible) { GatherFailed("GatherBuddy Reborn unloaded or its integration changed"); return; }
        if (now >= deadline || (!ipc.GatherActive && now - started > TimeSpan.FromSeconds(12)))
            { GatherFailed("GBR stopped before reaching the inventory targets. Check gathering levels, unlocks and settings"); return; }
        status = $"Gathering {gatherBatch.Count - remaining.Length}/{gatherBatch.Count} materials • {remaining[0].Name}: {data.Count(remaining[0].ItemId)}/{remaining[0].Target}.";
    }
    private void WaitCraft(DateTime now)
    {
        if (pending?.Recipe is not { } recipe) { BlockRoot("Craft target lost."); return; }
        bool busy = ipc.ArtisanBusy;
        busySeen |= busy;
        bool marked = !wasComplete && data.Complete(recipe.Id);
        bool output = data.Count(recipe.ResultId) > before;
        if (!busy && !menu.SynthesisActive && now - started >= TimeSpan.FromSeconds(3) && (marked || output))
        {
            ownsArtisan = false;
            retriedCrafts.Remove(recipe.Id);
            if (root?.Id == recipe.Id && !repeatRoot && !data.Complete(recipe.Id))
            {
                BlockRoot("Item appeared but the crafting log did not mark completion; inspect this recipe before retrying.");
                return;
            }
            Say(marked ? $"Crafting log confirmed: {recipe.Name}." : $"Inventory confirmed craft: {recipe.Name}.");
            if (repeatRoot && root?.Id == recipe.Id)
            {
                xpRepeats++;
                if (data.Level == beforeLevel && data.Experience <= beforeXp)
                { BlockRoot("Repeat craft gave no observable Blacksmith XP; avoiding futile repeats."); return; }
                root = null; repeatRoot = false;
            }
            nextScan = DateTime.MinValue; phase = Phase.Plan; return;
        }
        if (now >= deadline || (!busy && now - started > TimeSpan.FromSeconds(busySeen ? 15 : 25)))
        {
            int durability = data.GearCondition;
            if (durability >= 0 && durability < config.RepairThreshold)
                Pause($"Artisan could not complete the craft and gear is at {durability}%. Repair or check Artisan's repair options, then Resume.");
            else if (!busy && !menu.SynthesisActive && MissingIngredients(recipe) && retriedCrafts.Add(recipe.Id))
            {
                StopOwned();
                HoldForMaterials($"Artisan ran out of materials for {recipe.Name}. Rechecking ingredients and retrying once.", true);
            }
            else BlockRoot("Artisan did not confirm a successful craft. Check gear, durability, solver and unlocks.");
        }
        else status = $"Artisan crafting {recipe.Name}…";
    }
    private void WaitTravel(DateTime now)
    {
        if (!ipc.TravelLoaded) { Pause("Lifestream unloaded during travel. Travel manually and resume."); return; }
        if (client.TerritoryType == travelDestination && !ipc.TravelBusy)
        {
            ownsTravel = false;
            SetPhase(Phase.Navigate, 110);
            return;
        }
        if (now >= deadline || (!ipc.TravelBusy && now - started > TimeSpan.FromSeconds(20)))
        {
            Pause("Travel did not arrive at the intended zone. Check attunement or travel manually to The Aftcastle, then resume.");
        }
    }
    private void WaitGearset(DateTime now)
    {
        if (data.CurrentJob == desiredJob) { phase = Phase.Plan; return; }
        if (now >= deadline) Pause("Gearset change failed. Check the configured gearset number, then resume.");
    }

    internal static string JobName(uint job) => job switch
    {
        8 => "Carpenter", 9 => "Blacksmith", 10 => "Armorer", 11 => "Goldsmith",
        12 => "Leatherworker", 13 => "Weaver", 14 => "Alchemist", 15 => "Culinarian", _ => "Crafter"
    };

    private void Refresh()
    {
        if (!player.IsLoaded || !client.IsLoggedIn || condition.Any(ConditionFlag.BetweenAreas,ConditionFlag.BetweenAreas51))
        { level = 0; rows = []; if (!client.IsLoggedIn) { materialReport = null; inspectedRecipe = lastMaterialRecipe = null; } return; }
        level = data.Level;
        gatherableCache.Clear();
        gearsets.Clear();
        gearCondition = data.GearCondition;
        repairEnabled = ipc.ArtisanRepairEnabled;
        rows = data.Recipes.Select(r => new RecipeStatus(r, data.Complete(r.Id), data.Eligible(r), blocked.GetValueOrDefault(r.Id))).ToArray();
        UpdateMaterials();
        Publish();
    }
    private void Publish()
    {
        bool logReady = player.IsLoaded && client.IsLoggedIn && data.LogReady;
        View = new TrainerView(level, player.IsLoaded && client.IsLoggedIn, logReady, rows.Count,
            rows.Count(r => r.Complete), rows, ipc.ArtisanLoaded, ipc.NavLoaded, ipc.GatherLoaded, ipc.GatherCompatible,
            Running, Paused, ipc.TravelLoaded, phase.ToString(), status, root?.Name ?? "—", spent, history.ToArray(), materialReport, gearCondition, repairEnabled);
    }
}
