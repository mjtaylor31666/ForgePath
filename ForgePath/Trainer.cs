using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace ForgePath;

internal enum Phase { Idle, Plan, SwitchForScan, OpenLog, PrepareCraft, LeaveMenu, Navigate, LandForShop, OpenShop, Buy, WaitBuy, MarketSearch, WaitMarket, WaitMarketBuy, WaitGather, WaitMaterials, WaitCraft, WaitGearset, WaitTravel, NavigateRetainer, WaitRetainer }
internal sealed record RecipeStatus(RecipeInfo Recipe, bool Complete, bool Eligible, string? Blocked);
internal sealed record TrainerView(int Level, bool LoggedIn, bool LogReady, int Total, int Completed,
    IReadOnlyList<RecipeStatus> Rows, bool Artisan, bool Nav, bool Gather, bool GatherCompatible,
    bool Running, bool Paused, bool Travel, string Phase, string Status, string Current, long Spent, IReadOnlyList<string> History, MaterialReport? Materials = null, int GearCondition = -1, bool ArtisanRepairEnabled = false, uint CurrentJob = 0, bool BlacksmithNotebookReady = false, string ShoppingVendor = "", int ShoppingRemaining = 0, int ShoppingTotal = 0, long MarketSpent = 0, RecipeBand? ActiveSection = null, string PriceStatus = "", IReadOnlyList<MarketDiscount>? Discounts = null, bool RetainerReady = false, string RetainerStatus = "", long RetainerItems = 0);

internal sealed class Trainer(
    GameData data, Integrations ipc, Vendor vendor, MarketBoard market, CraftingMenu menu, Configuration config, IPlayerState player,
    IClientState client, IObjectTable objects, ICondition condition, ICommandManager commands, IPluginLog log)
{
    private readonly Dictionary<uint,string> blocked = new();
    private readonly HashSet<uint> notSold = [];
    private readonly HashSet<uint> marketFailed = [];
    private readonly HashSet<uint> failedSubcrafts = [];
    private ShopRoute? marketRoute;
    private bool marketRouteChecked;
    private long marketSpent;
    private int marketExtraUsed;
    private uint marketLine;
    private readonly UniversalisQuotes quotes = new();
    private Dictionary<(uint ItemId, bool Hq), uint> retainerStock = [];
    private readonly List<MaterialTarget> retainerBatch = [];
    private readonly Dictionary<uint, int> retainerBefore = [];
    private bool retainerReady, ownsRetainer;
    private string retainerStatus = "";
    private long retainerItems;
    private DateTime nextRetainerDismount;

    private int RetainerCount(uint id) => config.AutoRetainers && retainerReady ? RetainerStock.Count(retainerStock, id) : 0;
    private int AvailableIncludingRetainers(uint id) => (int)Math.Min(int.MaxValue, (long)data.Count(id) + RetainerCount(id));
    private void RefreshRetainers()
    {
        retainerStock = [];
        retainerReady = false;
        if (!config.AutoRetainers) { retainerStatus = "Retainer priority disabled."; return; }
        if (!player.IsLoaded || !client.IsLoggedIn) { retainerStatus = "Waiting for character."; return; }
        retainerReady = ipc.Retainers.TryInventory(player.ContentId, out retainerStock, out retainerStatus);
    }
    private readonly HashSet<uint> discountDeclined = [];
    private readonly Dictionary<uint, MarketDiscount> discountLines = [];
    private readonly Dictionary<uint, long> discountSpent = [];
    private RecipeBand? activeSection, inspectedBand, sessionSectionOnly;
    private string priceStatus = "";
    public void DisposeQuotes() => quotes.Dispose();

    private readonly HashSet<(uint Item, uint Npc, uint Shop, uint Zone)> rejectedShops = [];
    private readonly Dictionary<uint, ShopRoute?> shopRoutes = [];
    private IReadOnlyList<ShopTeleport> shopTeleports = [];
    private DateTime nextTeleportScan;
    private bool nativeTravel;
    private readonly VendorTravel vendorTravel = new();
    private readonly MarketHandoff marketHandoff = new();
    private bool flightPath, groundOnly, landingPathAttempted, landingForRoute;
    private DateTime landingStarted, descentStarted;
    private ShopVisit? shoppingVisit;
    private readonly List<MaterialTarget> purchaseBatch = [];
    private int purchaseExpected;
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
    private bool needsBlacksmithScan;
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
        inspectedBand = null;
        inspectedRecipe = id is uint recipeId ? data.Recipes.FirstOrDefault(r => r.Id == recipeId) : null;
        UpdateMaterials();
        Publish();
    }
    public void InspectSection(int min)
    {
        inspectedRecipe = null;
        inspectedBand = RecipeBand.ForLevel(min);
        UpdateMaterials();
        Publish();
    }

    public void StartSection(int min)
    {
        if (Running) return;
        Start();
        if (Running)
        {
            sessionSectionOnly = activeSection = RecipeBand.ForLevel(min);
            Say($"Training selected notebook section Lv. {activeSection}."); Publish();
        }
    }

    public void PreviewNext()
    {
        if (Running) { InspectMaterials(null); return; }
        if (!data.LogReady) { Say("Open the in-game crafting log to preview recipes."); Publish(); return; }
        RefreshRetainers();
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, AvailableIncludingRetainers, CanBuy, CanGather, CanCraft, CanMarket);
        var candidates = Candidates();
        inspectedBand = null;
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
            Say($"Added Artisan crafting list: ForgePath - {materialReport.Label}. The list was not started.");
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
    private MaterialPlanner MaterialsPlanner() =>
        new(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count,
            CanBuy, CanGather, IsGatherable, CanCraft, CanMarket, RetainerCount);
    private MaterialReport BuildMaterials(RecipeInfo recipe) => MaterialsPlanner().Build(recipe);
    private MaterialReport? BuildSection(RecipeBand band) =>
        MaterialsPlanner().BuildSection(band, Candidates());
    private bool SectionMode => !singleRecipe && !repeatRoot && (config.BatchLevelRanges || sessionSectionOnly != null);
    private void UpdateMaterials()
    {
        if (!ownsRetainer) RefreshRetainers();
        if (!player.IsLoaded || !client.IsLoggedIn) { materialReport = null; return; }
        if (!data.LogReady) return;
        if (inspectedBand is { } preview) { materialReport = BuildSection(preview); return; }
        if (inspectedRecipe == null && SectionMode && activeSection is { } band && Running)
        { materialReport = BuildSection(band); if (materialReport != null) return; }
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
        blocked.Clear(); notSold.Clear(); rejectedShops.Clear(); shopRoutes.Clear(); nextTeleportScan = DateTime.MinValue; failedGather.Clear(); gatherFailures.Clear(); retriedCrafts.Clear(); gearsets.Clear(); gatherBatch.Clear(); history.Clear(); spent = marketSpent = 0; marketFailed.Clear(); failedSubcrafts.Clear(); xpRepeats = 0;
        activeSection = inspectedBand = sessionSectionOnly = null; discountDeclined.Clear(); priceStatus = "";
        retainerItems = 0; retainerBatch.Clear(); retainerBefore.Clear(); RefreshRetainers();
        inspectedRecipe = lastMaterialRecipe = null; materialReport = pendingMaterialReport = waitingMaterialReport = null;
        gatherableCache.Clear();
        root = recipeId is uint id ? data.Recipes.FirstOrDefault(r => r.Id == id) : null;
        singleRecipe = recipeId.HasValue;
        if (singleRecipe && (root == null || data.Complete(root.Id) || root.Level > data.Level))
        { root = null; Say("Select an unlocked, unfinished recipe."); return; }
        repeatRoot = false;
        needsBlacksmithScan = true;
        contentId = player.ContentId;
        Running = true; Paused = false;
        phase = Phase.Plan;
        Say("Training started. Checking live inventory and crafting log.");
        Publish();
    }
    public void Stop(string reason = "Session ended. Start a new session to reset your budget and skips.")
    {
        StopOwned();
        activeSection = sessionSectionOnly = null;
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
    public void ClearBlocked() { discountDeclined.Clear(); marketFailed.Clear(); failedSubcrafts.Clear(); blocked.Clear(); notSold.Clear(); rejectedShops.Clear(); shopRoutes.Clear(); nextTeleportScan = DateTime.MinValue; failedGather.Clear(); gatherFailures.Clear(); retriedCrafts.Clear(); gearsets.Clear(); gatherableCache.Clear(); if (Running && phase == Phase.WaitMaterials) waitingExternalOnly = true; Refresh(); Say("Cleared session skips and material retries."); Publish(); }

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
        if (ownsRetainer) Try(ipc.Retainers.Stop, "RetainerReach");
        ownsRetainer = false; retainerBatch.Clear(); retainerBefore.Clear();
        if (ownsTravel) Try(ipc.StopTravel, "Lifestream");
        if (ownsNav) Try(ipc.StopNav, "vnavmesh");
        if (ownsGather) Try(ipc.StopGather, "GatherBuddy Reborn");
        if (ownsArtisan) Try(ipc.StopArtisan, "Artisan endurance");
        Try(vendor.Close, "supplier shop");
        ownsNav = ownsGather = ownsArtisan = ownsTravel = false;
        nativeTravel = false;
        ResetShopping();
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
                phase != Phase.WaitBuy && phase != Phase.WaitMarketBuy && phase != Phase.WaitTravel && phase != Phase.OpenLog &&
                phase != Phase.PrepareCraft && phase != Phase.LeaveMenu && phase != Phase.WaitMaterials && phase != Phase.WaitRetainer && ipc.ArtisanBusy)
            { status = "Waiting for Artisan to become idle."; Publish(); return; }

            switch (phase)
            {
                case Phase.Plan: Plan(); break;
                case Phase.SwitchForScan: SwitchForScan(now); break;
                case Phase.OpenLog: OpenLog(now); break;
                case Phase.PrepareCraft: PrepareCraft(now); break;
                case Phase.LeaveMenu: LeaveMenu(now); break;
                case Phase.Navigate: Navigate(now); break;
                case Phase.LandForShop: LandForShop(now); break;
                case Phase.OpenShop: OpenShop(now); break;
                case Phase.Buy: Buy(now); break;
                case Phase.WaitBuy: WaitBuy(now); break;
                case Phase.MarketSearch: SearchMarket(now); break;
                case Phase.WaitMarket: WaitMarket(now); break;
                case Phase.WaitMarketBuy: WaitMarketBuy(now); break;
                case Phase.WaitGather: WaitGather(now); break;
                case Phase.NavigateRetainer: NavigateRetainer(now); break;
                case Phase.WaitRetainer: WaitRetainer(now); break;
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

    private long ShoppingBudget => Math.Max(0, Math.Min((long)data.Gil, config.GilBudget - spent));
    private bool VendorReachable => config.AutoBuy && ipc.NavLoaded && ShoppingBudget > 0;
    private void RefreshShopRoutes()
    {
        shopRoutes.Clear(); marketRouteChecked = false; marketRoute = null;
        if (!config.AutoTeleportToShops) { shopTeleports = []; return; }
        if (DateTime.UtcNow < nextTeleportScan) return;
        nextTeleportScan = DateTime.UtcNow.AddSeconds(15);
        shopTeleports = data.ShopTeleports();
    }
    private ShopRoute? RouteFor(uint itemId)
    {
        if (!VendorReachable || notSold.Contains(itemId)) return null;
        if (!shopRoutes.TryGetValue(itemId, out var route))
            shopRoutes[itemId] = route = vendor.FindRoute(itemId, rejectedShops,
                config.AutoTeleportToShops ? shopTeleports : [], config.UseLifestream && ipc.TravelLoaded, ShoppingBudget);
        return route;
    }
    private bool CanBuy(uint id) => RouteFor(id) != null;
    private long MarketBudget => Math.Max(0, Math.Min(ShoppingBudget, config.MarketBudget - marketSpent));
    private ShopRoute? MarketRoute()
    {
        if (!config.AutoMarket || !ipc.NavLoaded || MarketBudget <= 0 || condition[ConditionFlag.OnFreeTrial]) return null;
        if (!marketRouteChecked)
        {
            marketRouteChecked = true;
            marketRoute = vendor.FindMarketRoute(config.AutoTeleportToShops ? shopTeleports : [],
                Math.Min(ShoppingBudget, MarketBudget));
        }
        return marketRoute;
    }
    private bool CanMarket(uint id) => !marketFailed.Contains(id) && config.MarketMaxUnitPrice > 0 &&
        data.Marketable(id) && MarketRoute() != null;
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
    private bool CanCraft(RecipeInfo r) => !failedSubcrafts.Contains(r.Id) && data.Eligible(r) &&
        (r.Job == GameData.BlacksmithJob || (config.AllowOtherCrafts &&
            (data.CurrentJob == r.Job || ResolveGearset(r.Job) > 0)));
    private WorkStep PlanNext(Planner planner, RecipeInfo recipe) =>
        config.WaitForMissingMaterials ? planner.NextRecovery(recipe) : planner.Next(recipe);
    private bool MissingIngredients(RecipeInfo recipe) =>
        recipe.Ingredients.GroupBy(i => i.ItemId).Any(g => data.Count(g.Key) < g.Sum(i => i.Amount));

    private RecipeInfo[] Candidates() => data.Recipes.Where(r => r.Level >= config.MinRecipeLevel &&
        r.Level <= config.MaxRecipeLevel && (sessionSectionOnly == null || sessionSectionOnly.Value.Contains(r.Level)) && !blocked.ContainsKey(r.Id) && data.Eligible(r) && !data.Complete(r.Id))
        .OrderByDescending(r => r.Level).ThenBy(r => r.Id).ToArray();

    private RecipeInfo? ChooseRoot(Planner planner, RecipeInfo[] candidates)
    {
        var first = candidates.FirstOrDefault();
        if (!config.SmartQueue || first == null) return first;
        var ranked = candidates.Where(r => r.Level >= first.Level - 5).Take(40)
            .Select(r => (Recipe: r, Step: planner.Next(r))).ToArray();
        return ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Craft).Recipe ??
            ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Buy).Recipe ??
            ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Gather).Recipe ??
            ranked.FirstOrDefault(x => x.Step.Kind == StepKind.Market).Recipe ?? first;
    }

    private void Plan()
    {
        if (config.AutoRetainers && ipc.Retainers.Loaded && ipc.Retainers.Busy)
        { status = "Waiting for an existing RetainerReach task to finish."; return; }
        RefreshRetainers();
        vendor.ClearRoute();
        ResetShopping();
        RefreshShopRoutes();
        gearsets.Clear();
        if (needsBlacksmithScan || root == null)
        {
            needsBlacksmithScan = true;
            if (!data.IsBlacksmith)
            {
                SetPhase(Phase.SwitchForScan, 25);
                Say("Switching to Blacksmith before scanning your crafting log.");
                return;
            }
            if (!menu.ReadyForJob(GameData.BlacksmithJob))
            {
                SetPhase(Phase.OpenLog, 25);
                Say("Opening the Blacksmith crafting notebook before scanning recipes.");
                return;
            }
            needsBlacksmithScan = false;
        }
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
            needsBlacksmithScan = true;
            return;
        }
        if (singleRecipe && root != null && !data.Eligible(root))
        { BlockRoot("Selected recipe is not unlocked or is above your current level."); return; }
        if (!singleRecipe && sessionSectionOnly == null && !config.ContinueAt100 && data.Level >= 100)
        { Stop("Blacksmith level 100 reached! Enable 'finish log at level 100' to continue."); return; }
        if (data.EmptySlots == 0) { Pause("Inventory is full. Free a bag slot and resume."); return; }
        if (ipc.ArtisanStopped) { Stop("Artisan has an external stop request. Clear it in Artisan."); return; }
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count, CanBuy, CanGather, CanCraft, CanMarket);
        var rankingPlanner = config.AutoRetainers && retainerReady ? new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, AvailableIncludingRetainers, CanBuy, CanGather, CanCraft, CanMarket) : planner;
        MaterialReport? sectionReport = null;
        var eligible = Candidates();
        if (SectionMode)
        {
            var nextBand = sessionSectionOnly ?? RecipeBands.Choose(eligible, activeSection);
            if (nextBand != activeSection && nextBand is { } newBand)
                Say($"Planning all unfinished eligible recipes in Blacksmith Lv. {newBand}.");
            activeSection = nextBand;
            if (activeSection is { } band)
            {
                sectionReport = BuildSection(band);
                eligible = eligible.Where(r => band.Contains(r.Level)).ToArray();
                if (sectionReport?.Section is { Included.Count: > 0 } planned)
                {
                    // Keep the same dependency-first order used by the shared
                    // inventory simulation. A deferred root must not block
                    // other available recipes in this section.
                    var next = planned.Included[0];
                    if (root?.Id != next.Id)
                    {
                        root = next; lastMaterialRecipe = next;
                        Say($"Next in Lv. {band}: {next.Name} ({planned.Included.Count} eligible recipes planned).");
                    }
                }
            }
        }
        else activeSection = null;
        if (root == null)
        {
            // Single-recipe and repeat behavior stays unchanged.
            root = ChooseRoot(rankingPlanner, eligible);
            repeatRoot = false;
            if (root == null && sessionSectionOnly == null && config.RepeatForExperience && data.Level < 100 && xpRepeats < config.MaxXpRepeats)
            {
                // Only when no unblocked first-time recipe is currently eligible. Prefer runnable repeat crafts.
                root = QueueSelection.Repeat(data.Recipes.Where(r => r.Level >= config.MinRecipeLevel && r.Level <= config.MaxRecipeLevel &&
                    data.Eligible(r) && data.Complete(r.Id) && !blocked.ContainsKey(r.Id)), rankingPlanner, config.WaitForMissingMaterials);
                repeatRoot = root != null;
            }
            if (root == null)
            {
                if (sessionSectionOnly is { } selectedBand) { Stop($"Selected Lv. {selectedBand} section has no remaining eligible unfinished recipes."); return; }
                var inRange = data.Recipes.Where(r => r.Level >= config.MinRecipeLevel && r.Level <= config.MaxRecipeLevel && r.Level <= data.Level).ToArray();
                var unlocked = inRange.Where(data.Eligible).ToArray();
                int done = unlocked.Count(r => data.Complete(r.Id));
                string detail = $"Blacksmith Lv. {data.Level}: {inRange.Length} recipes in your level range, {unlocked.Length} unlocked, {done} completed, {blocked.Count} session skips.";
                string tip = !config.RepeatForExperience ? "Enable XP repeats to level past completed recipes." :
                    xpRepeats >= config.MaxXpRepeats ? "XP repeat cap reached. Increase the cap or start a new session." :
                    unlocked.Length == 0 ? "No unlocked recipes detected after opening the Blacksmith tab. Check recipe level filters and send the Activity log." :
                    "No obtainable repeat recipe. Check Materials, unlocks and source settings.";
                Stop($"{detail} {tip}");
                return;
            }
            lastMaterialRecipe = root;
            UpdateMaterials();
            Say($"{(repeatRoot ? "XP repeat" : "Next unfinished recipe")}: {root.Name} (Lv. {root.Level}).");
        }

        pending = PlanNext(planner, root);
        var rootReport = config.AutoRetainers || config.AutoBuy && (config.BatchPurchases || config.CompareUniversalis) || pending.Kind is StepKind.Gather or StepKind.Buy or StepKind.Market or StepKind.Blocked
            ? BuildMaterials(root) : null;
        pendingMaterialReport = sectionReport?.Section is { Included.Count: > 0 } && sectionReport.Section.Included.Any(r => r.Id == root.Id)
            ? sectionReport : rootReport;
        if (pendingMaterialReport?.Section != null && inspectedRecipe == null && inspectedBand == null)
            materialReport = pendingMaterialReport;
        // The inventory report reserves remote stock across the selected section.
        // Never quote, buy, gather, or craft a missing intermediate until the
        // entire retainer request has landed in the real player inventory.
        if (config.AutoRetainers && pendingMaterialReport is { Targets.Count: > 0 })
        {
            if (!retainerReady)
            { Pause(retainerStatus + " Resume after it is ready, or disable retainer priority in Settings."); return; }
            if (pendingMaterialReport.RetainerTargets.Count > 0)
            {
                retainerBatch.Clear();
                retainerBatch.AddRange(pendingMaterialReport.RetainerTargets);
                pending = new(StepKind.Retainer, null, null, 0, "Retrieve stored materials first.");
                SetPhase(Phase.LeaveMenu, 25);
                Say($"Retainers first: {retainerBatch.Count} material type(s), {retainerBatch.Sum(t => t.Missing)} units requested.");
                return;
            }
        }
        if (pending.Kind == StepKind.Blocked)
        {
            if (config.WaitForMissingMaterials && pendingMaterialReport is { Targets.Count: > 0 })
            { HoldForMaterials(pending.Message); return; }
            BlockRoot(pending.Message); return;
        }
        // First select a single grouped visit for the whole active section
        // (or just the current recipe when batch mode is disabled).
        // Price checks yield the framework rather than block the game.
        var optimized = PrepareOptimizedShopping(pendingMaterialReport);
        if (optimized == 1) return;
        if (optimized == 0)
        {
            // An unaffordable section cart falls back to the current recipe.
            var batch = pendingMaterialReport;
            if (batch?.Section != null)
            {
                pendingMaterialReport = rootReport;
                optimized = PrepareOptimizedShopping(rootReport);
                if (optimized == 1) return;
            }
            if (optimized == 0)
            {
                if (pending.Kind == StepKind.Market) PrepareMarketShopping();
                else PrepareShopping(planner);
            }
            if (batch?.Section != null) pendingMaterialReport = batch;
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
            case StepKind.Retainer:
                SetPhase(Phase.NavigateRetainer, 100);
                nextRetainerDismount = DateTime.MinValue;
                return;
            case StepKind.Craft:
                var recipe = pending.Recipe!;
                if (data.CurrentJob == recipe.Job) { phase = Phase.Plan; return; }
                SwitchJob(recipe.Job);
                return;
            case StepKind.Buy:
            case StepKind.Market:
                if (shoppingVisit == null) { if (pending.Kind == StepKind.Market && pending.Material is { } missingMarket) marketFailed.Add(missingMarket.ItemId); phase = Phase.Plan; return; }
                if (!NextPurchase()) { FinishShoppingVisit(); return; }
                vendor.Select(shoppingVisit.Route);
                SetPhase(Phase.Navigate, 110);
                Say($"Shopping for {pendingMaterialReport?.Label ?? root.Name}: {purchaseBatch.Count} material type(s) at {vendor.CurrentName}.");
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
    private void NavigateRetainer(DateTime now)
    {
        if (now >= deadline) { Pause("Could not reach the Summoning Bell. Stand beside one and Resume."); return; }
        if (!ipc.Retainers.Loaded) { Pause("RetainerReach was unloaded. Enable it and Resume."); return; }
        if (ipc.Retainers.Busy) { Pause("RetainerReach already has unrelated work. Finish it and Resume."); return; }
        if (ipc.GatherCompatible && ipc.GatherBusy || ipc.TravelLoaded && ipc.TravelBusy)
        { Pause("Another gathering/travel task is running. Finish it and Resume."); return; }
        if (!LeaveCraftingMenu()) return;
        if (condition.Any(ConditionFlag.Mounted, ConditionFlag.InFlight))
        {
            if (now >= nextRetainerDismount)
            { data.TryLandOrDismount(); nextRetainerDismount = now.AddSeconds(2); }
            status = "Landing/dismounting before using the Summoning Bell.";
            return;
        }
        if (!ipc.Retainers.Reachable)
        {
            var bell = ipc.Retainers.Nearest();
            if (bell == null || !bell.IsTargetable || !ipc.NavLoaded)
            { Pause("Stored materials found. No reachable Summoning Bell here. Move beside one and Resume (no gil spent)."); return; }
            if (!ipc.NavReady) { status = "Waiting for vnavmesh to load the bell route."; return; }
            if (ownsNav)
            {
                if (!ipc.NavBusy && now - started > TimeSpan.FromSeconds(5))
                    Pause("Navigation ended before reaching the Summoning Bell. Move closer and Resume.");
                return;
            }
            if (ipc.NavBusy) { Pause("Another vnavmesh path is active. Finish it and Resume."); return; }
            ownsNav = ipc.MoveNear(bell.Position, false, 2.5f);
            if (!ownsNav) { Pause("Could not path to the Summoning Bell. Move closer and Resume."); return; }
            started = now;
            Say("Walking to the Summoning Bell to retrieve stored materials.");
            return;
        }
        if (ownsNav) { ipc.StopNav(); ownsNav = false; return; }
        if (ipc.NavLoaded && ipc.NavBusy) { Pause("Stop unrelated navigation before using the bell."); return; }
        if (!SafeToOpenMenu()) return;
        RefreshRetainers();
        if (!retainerReady) { Pause(retainerStatus); return; }
        if (retainerBatch.All(t => data.Count(t.ItemId) >= t.Target)) { phase = Phase.Plan; return; }
        var quantities = RetainerStock.Select(retainerBatch, data.Count, retainerStock);
        // A changed cache must be replanned, not blindly submitted or bought.
        if (quantities.Count == 0)
        { Pause("Retainer holdings changed since planning. Refresh AllaganTools and Resume."); return; }
        retainerBefore.Clear();
        foreach (var t in retainerBatch) retainerBefore[t.ItemId] = data.Count(t.ItemId);
        if (!ipc.Retainers.Start(quantities, out var reason))
        { Pause("RetainerReach could not start: " + reason); return; }
        ownsRetainer = true;
        SetPhase(Phase.WaitRetainer, 600);
        Say($"RetainerReach retrieving {quantities.Values.Sum(q => (long)q)} requested units across all retainers.");
    }

    private void WaitRetainer(DateTime now)
    {
        if (!ipc.Retainers.Loaded) { Pause("RetainerReach was unloaded during retrieval. Verify inventory before resuming."); return; }
        if (now >= deadline) { Pause("RetainerReach retrieval timed out. Check retainer UI and bags before resuming."); return; }
        if (ipc.Retainers.Busy) { status = "RetainerReach: " + ipc.Retainers.State; return; }
        if (condition.Any(ConditionFlag.OccupiedInEvent, ConditionFlag.Casting))
        { status = "Waiting for the retainer interface to close."; return; }
        ownsRetainer = false;
        long received = retainerBefore.Sum(x => (long)Math.Max(0, data.Count(x.Key) - x.Value));
        retainerItems += received;
        bool fulfilled = retainerBatch.All(t => data.Count(t.ItemId) >= t.Target);
        retainerBatch.Clear(); retainerBefore.Clear();
        RefreshRetainers();
        if (!fulfilled || ipc.Retainers.State is "Error" or "Aborted")
        { Pause($"RetainerReach retrieved {received} units, but a target was not confirmed. {ipc.Retainers.Error} Refresh retainer data and Resume."); return; }
        Say($"Retainer retrieval verified: {received} units received. Rechecking remaining shortages before shopping.");
        needsBlacksmithScan = true;
        phase = Phase.Plan;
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

    private void SwitchForScan(DateTime now)
    {
        if (now >= deadline) { Pause("Could not leave the previous job/menu. Close any dialogue, then Resume."); return; }
        if (data.IsBlacksmith) { phase = Phase.Plan; return; }
        if (!LeaveCraftingMenu()) return;
        SwitchJob(GameData.BlacksmithJob);
    }

    private void SwitchJob(uint job)
    {
        int gearset = data.ResolveGearset(job, config.GearsetFor(job));
        if (gearset is < 1 or > 100)
        { Pause($"No saved {JobName(job)} gearset found. Save one or switch manually, then Resume."); return; }
        desiredJob = job;
        commands.ProcessCommand($"/gearset change {gearset}");
        SetPhase(Phase.WaitGearset, 15);
        Say($"Switching to {JobName(job)} gearset #{gearset}.");
    }

    private void OpenLog(DateTime now)
    {
        bool scan = needsBlacksmithScan || root == null;
        uint? anchor = scan ? data.Recipes.FirstOrDefault(r => r.Level <= data.Level)?.Id : root?.Id;
        switch (handoff.Poll(now, SafeToOpenMenu(), scan ? menu.ReadyForJob(GameData.BlacksmithJob) : data.LogReady))
        {
            case MenuAction.Open: menu.Open(anchor); break;
            case MenuAction.Ready:
                Refresh();
                phase = Phase.Plan;
                Say(scan ? "Blacksmith crafting notebook loaded. Scanning unlocked recipes." : "Crafting log loaded. Continuing queue.");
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
                if (!data.EligibleNow(recipe)) { BlockRoot($"Game reports {recipe.Name} locked on {JobName(recipe.Job)}. Check its recipe requirements."); return; }
                if (MissingIngredients(recipe) ||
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

    private void ResetShopping()
    {
        shoppingVisit = null;
        purchaseBatch.Clear();
        purchaseExpected = 0;
        market.Reset(); marketLine = 0; marketExtraUsed = 0;
        discountLines.Clear(); discountSpent.Clear();
        vendorTravel.Reset();
        marketHandoff.Reset(); vendor.MarketInteractionDistance = MarketHandoff.ArrivalDistance;
        flightPath = groundOnly = landingPathAttempted = landingForRoute = false;
    }

    // 0 = no grouped visit; 1 = wait for price quotes; 2 = prepared.
    private int PrepareOptimizedShopping(MaterialReport? report)
    {
        if (report == null || root == null || pending == null ||
            report.RetainerTargets.Count > 0 || report.Targets.Any(t => t.Source == MaterialSource.Manual) ||
            (report.Section == null && !config.BatchPurchases && !config.CompareUniversalis)) return 0;
        var targets = report.VendorTargets.Where(t => !notSold.Contains(t.ItemId) && data.Count(t.ItemId) < t.Target).ToArray();
        var routes = targets.SelectMany(t => vendor.FindRoutes(t.ItemId, rejectedShops,
            config.AutoTeleportToShops ? shopTeleports : [], config.UseLifestream && ipc.TravelLoaded, ShoppingBudget))
            .Where(r => r.Offer.Price > 0 && r.Offer.Price <= config.MaxUnitPrice).ToArray();
        var comparisons = targets.Where(t => !discountDeclined.Contains(t.ItemId) && !marketFailed.Contains(t.ItemId) && data.Marketable(t.ItemId))
            .Select(t => new { Target = t, Route = routes.Where(r => r.Offer.ItemId == t.ItemId &&
                !(r.Offer.ShopId == 0 && r.Offer.Price == 1)).MinBy(r => r.Offer.Price) })
            .Where(x => x.Route != null).Select(x => new VendorComparison(x.Target, x.Route!.Offer.Price)).ToArray();
        var marketRoute = config.CompareUniversalis && comparisons.Length > 0 ? MarketRoute() : null;
        if (marketRoute != null)
        {
            uint world = player.CurrentWorld.RowId;
            var now = DateTime.UtcNow;
            if (!quotes.Ensure(world, comparisons.Select(x => x.Target.ItemId), now))
            { priceStatus = quotes.Status; if (status != priceStatus) Say(priceStatus); return 1; }
            priceStatus = quotes.Status;
            var discounts = PriceComparison.Cheaper(comparisons, id => quotes.Get(world, id, now),
                config.MarketMaxExtra, MarketBudget, config.MarketMaxUnitPrice, marketRoute.Teleport?.Cost ?? 0);
            if (discounts.Count > 0)
            {
                foreach (var line in discounts) discountLines[line.Target.ItemId] = line;
                var marketTargets = discounts.Select(x => x.Target).Concat(report.MarketTargets
                    .Where(t => CanMarket(t.ItemId))).DistinctBy(t => t.ItemId).ToArray();
                long estimate = discounts.Sum(x => x.EstimatedCost) + (marketRoute.Teleport?.Cost ?? 0);
                long saving = discounts.Sum(x => x.Saving) - (marketRoute.Teleport?.Cost ?? 0);
                shoppingVisit = new(marketRoute, marketTargets, estimate);
                purchaseBatch.AddRange(marketTargets);
                priceStatus = $"Universalis: {discounts.Count} cheaper material(s), estimated {saving:N0} gil saved after market travel. Live prices must still beat NPCs.";
                Say(priceStatus);
                return NextPurchase() ? 2 : 0;
            }
        }
        else if (!config.CompareUniversalis) priceStatus = "Universalis comparison disabled.";
        // If the estimated section total cannot fit the remaining budget,
        // prioritize the current recipe rather than buying random future stock.
        if (report.Section != null)
        {
            long estimatedNpc = 0;
            foreach (var target in targets)
            {
                var route = routes.Where(r => r.Offer.ItemId == target.ItemId).MinBy(r => (long)r.Offer.Price * target.Missing);
                if (route == null) { estimatedNpc = long.MaxValue; break; }
                estimatedNpc += (long)route.Offer.Price * target.Missing;
            }
            if (estimatedNpc > ShoppingBudget) return 0;
        }
        if (targets.Length > 0 && VendorReachable && (config.BatchPurchases || report.Section != null))
        {
            var visit = ShopSelection.ChooseVisit(targets, routes, ShoppingBudget, config.MaxUnitPrice, data.Count);
            if (visit != null)
            {
                shoppingVisit = visit; purchaseBatch.AddRange(visit.Targets);
                return NextPurchase() ? 2 : 0;
            }
        }
        if (report.Section != null && report.MarketTargets.Count > 0 && MarketRoute() is { } board)
        {
            var marketTargets = report.MarketTargets.Where(t => CanMarket(t.ItemId)).ToArray();
            if (marketTargets.Length > 0)
            {
                shoppingVisit = new(board, marketTargets, board.Teleport?.Cost ?? 0);
                purchaseBatch.AddRange(marketTargets);
                return NextPurchase() ? 2 : 0;
            }
        }
        return 0;
    }

    private void PrepareShopping(Planner planner)
    {
        if (root == null || pending == null || !VendorReachable) return;
        ShopVisit? visit = null;
        // Never front-load gil spending when the root has an unresolved manual
        // dependency. If expansion disagrees with the concrete next buy, keep that
        // safe concrete step instead of buying an unrelated alternative.
        if (config.BatchPurchases && pendingMaterialReport is { } report &&
            report.VendorTargets.Count > 0 && !report.Targets.Any(t => t.Source == MaterialSource.Manual) &&
            (pending.Kind != StepKind.Buy || report.VendorTargets.Any(t => t.ItemId == pending.Material?.ItemId && t.Target >= pending.InventoryTarget)) &&
            planner.Next(root).Kind != StepKind.Blocked)
        {
            var targets = report.VendorTargets.Where(t => !notSold.Contains(t.ItemId)).ToArray();
            var routes = targets.SelectMany(t => vendor.FindRoutes(t.ItemId, rejectedShops,
                config.AutoTeleportToShops ? shopTeleports : [], config.UseLifestream && ipc.TravelLoaded, ShoppingBudget));
            visit = ShopSelection.ChooseVisit(targets, routes, ShoppingBudget, config.MaxUnitPrice, data.Count);
        }
        if (visit == null && pending.Kind == StepKind.Buy && pending.Material is { } item)
        {
            var route = RouteFor(item.ItemId);
            if (route != null)
            {
                int have = data.Count(item.ItemId);
                int missing = Math.Max(0, pending.InventoryTarget - have);
                if (missing > 0)
                    visit = new(route, [new(item.ItemId, item.Name, have, missing, pending.InventoryTarget, MaterialSource.Vendor, IsGatherable(item.ItemId))],
                        (long)route.Offer.Price * missing + (route.Teleport?.Cost ?? 0));
            }
        }
        if (visit == null) return;
        shoppingVisit = visit;
        purchaseBatch.AddRange(visit.Targets);
        if (!NextPurchase()) ResetShopping();
    }

    private void PrepareMarketShopping()
    {
        if (pending?.Material is not { } item || MarketRoute() is not { } route) return;
        int have = data.Count(item.ItemId);
        var targets = pendingMaterialReport?.MarketTargets.Where(t => CanMarket(t.ItemId)).ToList() ?? [];
        if (!targets.Any(t => t.ItemId == item.ItemId && t.Target >= pending.InventoryTarget))
            targets = [new(item.ItemId, item.Name, have, Math.Max(0, pending.InventoryTarget-have),
                pending.InventoryTarget, MaterialSource.Market, IsGatherable(item.ItemId))];
        shoppingVisit = new(route, targets, route.Teleport?.Cost ?? 0);
        purchaseBatch.AddRange(targets);
        NextPurchase();
    }

    // Recheck live stock before every line (including after travel). The queue is
    // scoped to this root recipe and is discarded when paused, skipped or replanned.
    private bool NextPurchase()
    {
        while (purchaseBatch.Count > 0)
        {
            var line = purchaseBatch[0];
            int missing = Math.Max(0, line.Target - data.Count(line.ItemId));
            if (missing > 0)
            {
                pending = new(shoppingVisit?.Route.Offer.MarketBoard == true ? StepKind.Market : StepKind.Buy, null, new(line.ItemId, line.Name, missing), Math.Min(99, missing),
                    $"Buy {missing} × {line.Name}.", line.Target);
                return true;
            }
            purchaseBatch.RemoveAt(0);
        }
        return false;
    }

    private void FinishShoppingVisit()
    {
        var name = shoppingVisit?.Route.Offer.NpcName ?? vendor.CurrentName;
        vendor.ClearRoute();
        ResetShopping();
        Say($"Shopping visit at {name} finished. Checking remaining {(activeSection != null ? "section" : "recipe")} materials.");
        phase = Phase.Plan;
    }

    private void RejectShopItem(uint itemId, ShopRoute route)
    {
        var offer = route.Offer;
        rejectedShops.Add((itemId, offer.NpcId, offer.ShopId, offer.Territory));
        if (rejectedShops.Count(x => x.Item == itemId) >= 8) notSold.Add(itemId);
    }

    private void RejectVendor(string why)
    {
        if (vendor.IsMarket)
        {
            foreach (var line in purchaseBatch)
                if (discountLines.ContainsKey(line.ItemId)) discountDeclined.Add(line.ItemId); else marketFailed.Add(line.ItemId);
        }
        else if (vendor.Route is { } route)
            foreach (var line in purchaseBatch) RejectShopItem(line.ItemId, route);
        StopOwned();
        vendor.ClearRoute();
        shopRoutes.Clear();
        Say($"{why} Trying another gil shop, gathering or crafting.");
        phase = Phase.Plan;
    }

    private bool VendorTravelBusy => condition.Any(ConditionFlag.Crafting, ConditionFlag.Gathering,
        ConditionFlag.OccupiedInEvent, ConditionFlag.Casting, ConditionFlag.Mounting, ConditionFlag.Mounting71);

    private void Navigate(DateTime now)
    {
        if (vendor.Route is not { } route) { phase = Phase.Plan; return; }
        if (client.TerritoryType != vendor.Zone)
        {
            // Flying characters must land before a cross-zone travel request.
            if (condition[ConditionFlag.InFlight]) { BeginLanding(now, true); return; }
            if (ipc.NavBusy || (ipc.TravelLoaded && ipc.TravelBusy))
            { Pause("Another navigation/travel job is active. Finish it and resume."); return; }
            if (VendorTravelBusy) return;
            if (route.Teleport is { } teleport)
            {
                long reserve = Math.Min(Math.Max(0, ShoppingBudget - teleport.Cost),
                    Math.Max((long)route.Offer.Price, (shoppingVisit?.EstimatedCost ?? route.Offer.Price) - teleport.Cost));
                if (!data.TeleportToShop(teleport, Math.Max(0, ShoppingBudget - reserve), config.MaxShopTeleportFee, out uint fee))
                { RejectVendor("Shop teleport unavailable or exceeds your gil limit."); return; }
                spent += fee; // conservative reservation of the displayed live fare
                nativeTravel = true;
                travelDestination = teleport.Territory;
                SetPhase(Phase.WaitTravel, 90);
                Say($"Teleporting to {vendor.CurrentName}'s zone ({fee:N0} gil).");
                return;
            }
            if (!route.Lifestream || !config.UseLifestream || !ipc.TravelLoaded)
            { RejectVendor("Vendor territory is not reachable."); return; }
            travelDestination = client.TerritoryType == 129 ? 128u : 129u;
            ownsTravel = true;
            ipc.Travel(travelDestination == 128 ? "Aftcastle" : "tp Limsa Lominsa");
            SetPhase(Phase.WaitTravel, 150);
            Say(travelDestination == 128 ? "Taking the Aftcastle aethernet shard." : "Traveling to Limsa Lominsa with Lifestream.");
            return;
        }
        if (vendor.InRange)
        {
            BeginLanding(now, false);
            return;
        }
        if (!ipc.NavLoaded) { RejectVendor("vnavmesh unloaded."); return; }
        if (now >= deadline)
        {
            if (flightPath) { FallBackToGround(now, "Flight timed out."); return; }
            RejectVendor("Vendor path timed out."); return;
        }
        if (!ipc.NavReady) { status = "Waiting for vnavmesh to build the current map."; return; }
        if (ownsNav)
        {
            if (flightPath && (!data.CanFly() || !condition.Any(ConditionFlag.Mounted, ConditionFlag.InFlight)))
            { FallBackToGround(now, "Flight is no longer available."); return; }
            if (!ipc.NavBusy && now - started > TimeSpan.FromSeconds(4))
            {
                if (flightPath) { FallBackToGround(now, "Flight path ended before reaching the selected vendor."); return; }
                RejectVendor("vnavmesh stopped before reaching the selected vendor.");
            }
            return;
        }
        if (ipc.NavBusy) { Pause("vnavmesh already has an unrelated path."); return; }
        if (vendor.Position is not { } position || objects.LocalPlayer is not { } local)
        { RejectVendor("Vendor location unavailable."); return; }

        bool airborne = condition[ConditionFlag.InFlight];
        bool mounted = condition[ConditionFlag.Mounted] || airborne;
        bool allowFly = config.FlyForShops && !groundOnly;
        bool canFly = data.CanFly();
        var action = vendorTravel.Depart(now, config.MountForShops, allowFly,
            System.Numerics.Vector3.Distance(local.Position, position), config.ShopMountDistance,
            mounted, airborne, VendorTravelBusy, !mounted && data.CanMount(), canFly);
        if (action == VendorTravelAction.Wait) return;
        if (action == VendorTravelAction.Mount)
        {
            if (data.MountUp()) Say($"Mounting up for the trip to {vendor.CurrentName}.");
            else vendorTravel.MountRejected(now);
            return;
        }
        if (airborne && action != VendorTravelAction.Fly)
        { BeginLanding(now, true); return; }
        flightPath = action == VendorTravelAction.Fly;
        ownsNav = true;
        if (!ipc.MoveNear(position, flightPath, vendor.IsMarket ? MarketHandoff.PathTolerance : 2.5f))
        {
            if (flightPath) { FallBackToGround(now, "vnavmesh could not start a flight path."); return; }
            RejectVendor("vnavmesh could not start the vendor route."); return;
        }
        started = now;
        var verb = flightPath ? "Flying" : action == VendorTravelAction.Ride ? "Riding" : "Walking";
        Say($"{verb} to {vendor.CurrentName} with vnavmesh.");
    }

    private void FallBackToGround(DateTime now, string reason)
    {
        if (ownsNav) ipc.StopNav();
        ownsNav = false;
        flightPath = false;
        groundOnly = true;
        Say($"{reason} Using ground navigation instead.");
        if (condition[ConditionFlag.InFlight]) BeginLanding(now, true);
        else SetPhase(Phase.Navigate, 110);
    }

    private void BeginLanding(DateTime now, bool forRoute)
    {
        if (ownsNav) ipc.StopNav();
        ownsNav = false;
        flightPath = false;
        landingForRoute = forRoute;
        landingPathAttempted = false;
        landingStarted = now;
        vendorTravel.BeginArrival(now);
        SetPhase(Phase.LandForShop, 25);
        Say(condition[ConditionFlag.InFlight] ? $"Landing near {vendor.CurrentName}." :
            condition[ConditionFlag.Mounted] ? $"Dismounting near {vendor.CurrentName}." : $"Approaching {vendor.CurrentName}.");
    }

    private void LandForShop(DateTime now)
    {
        bool airborne = condition[ConditionFlag.InFlight];
        bool mounted = condition[ConditionFlag.Mounted] || airborne;
        if (now >= deadline)
        { Pause("Could not safely land or dismount near the vendor. Land manually, then Resume."); return; }

        // If direct landing was not possible, make one bounded descent to a
        // navmesh-confirmed floor point. Never open a shop while still airborne.
        if (ownsNav)
        {
            if (!ipc.NavLoaded) { Pause("vnavmesh unloaded during landing. Land manually, then Resume."); return; }
            if (airborne && (ipc.NavBusy || now - descentStarted < TimeSpan.FromSeconds(2))) return;
            ipc.StopNav();
            ownsNav = false;
        }
        if (ipc.NavLoaded && ipc.NavBusy) return; // wait for the stopped path to settle

        var action = vendorTravel.Arrive(now, mounted, airborne, VendorTravelBusy);
        if (action == VendorTravelAction.TimedOut)
        { Pause("Landing timed out. Land manually, then Resume."); return; }
        if (airborne && !landingPathAttempted && now - landingStarted >= TimeSpan.FromSeconds(3) &&
            !VendorTravelBusy && ipc.NavLoaded && ipc.NavReady && objects.LocalPlayer is { } local)
        {
            landingPathAttempted = true;
            try
            {
                if (ipc.FloorPoint(local.Position + new System.Numerics.Vector3(0, 1, 0)) is { } floor &&
                    ipc.MoveNear(floor + new System.Numerics.Vector3(0, 0.3f, 0), true, 0.65f))
                {
                    ownsNav = true;
                    descentStarted = now;
                    Say("Descending to a nearby navigable landing point.");
                    return;
                }
            }
            catch (Exception ex) { log.Warning($"ForgePath landing mesh query unavailable: {ex.Message}"); }
        }
        if (action == VendorTravelAction.Dismount) { data.TryLandOrDismount(); return; }
        if (action != VendorTravelAction.Interact) return;
        if (landingForRoute || client.TerritoryType != vendor.Zone || !vendor.InRange)
        {
            // Ground-only for the final approach, preventing a fly/dismount loop.
            // For a cross-zone trip, a fresh landing/flight decision is made after travel.
            groundOnly = client.TerritoryType == vendor.Zone;
            vendorTravel.Reset();
            SetPhase(Phase.Navigate, 110);
            return;
        }
        if (vendor.IsMarket)
        {
            marketHandoff.Begin(now);
            SetPhase(Phase.OpenShop, 45);
            Say($"At the Market Board ({vendor.DistanceToTarget:F1} yalms). Waiting for interaction.");
            return;
        }
        vendor.Interact();
        SetPhase(Phase.OpenShop, 15);
        Say(vendor.IsMarket ? "Opening the Market Board." : $"Opening {vendor.CurrentName}'s gil shop.");
    }

    private void OpenShop(DateTime now)
    {
        if (vendor.IsMarket)
        {
            if (vendor.MarketVisible && !vendor.OpenedByUs)
            { Pause("A Market Board window was already open. Close it and resume ForgePath."); return; }
            bool busy = VendorTravelBusy || condition.Any(ConditionFlag.Mounted, ConditionFlag.InFlight, ConditionFlag.Jumping) ||
                vendor.MarketOpeningBlocked || (ipc.NavLoaded && ipc.NavBusy);
            vendor.MarketInteractionDistance = marketHandoff.Distance;
            switch (marketHandoff.Next(now, market.Ready, vendor.MarketVisible, busy, vendor.InRange))
            {
                case MarketOpenAction.Ready:
                    Say("Market Board interface verified. Searching for missing materials.");
                    SetPhase(Phase.MarketSearch, 25); return;
                case MarketOpenAction.Approach:
                    groundOnly = true; vendorTravel.Reset();
                    Say($"Moving closer to Market Board ({vendor.DistanceToTarget:F1} yalms)." );
                    SetPhase(Phase.Navigate, 25); return;
                case MarketOpenAction.Interact:
                    Say($"Opening Market Board (attempt {marketHandoff.Attempts}/3, {vendor.DistanceToTarget:F1} yalms). {vendor.InteractMarket(marketHandoff.Attempts == 2)}");
                    return;
                case MarketOpenAction.TimedOut:
                    Pause($"Market Board did not open after {marketHandoff.Attempts} attempts ({vendor.DistanceToTarget:F1} yalms). Move right next to it and resume."); return;
                default: return;
            }
        }
        if (vendor.Ready) { SetPhase(Phase.Buy, 15); return; }
        vendor.SelectKnownShopMenu();
        if (now >= deadline) RejectVendor("Gil shop did not open or could not be verified.");
    }

    private void Buy(DateTime now)
    {
        if (!NextPurchase()) { FinishShoppingVisit(); return; }
        if (pending?.Material is not { } material) { BlockRoot("No pending purchase."); return; }
        if (!config.AutoBuy) { Pause("NPC buying disabled in settings. Resume to replan."); return; }
        if (!vendor.Ready)
        {
            if (now >= deadline) RejectVendor("Gil shop closed or could not be verified.");
            return;
        }
        if (data.EmptySlots == 0) { Pause("Inventory is full. Free a bag slot and resume."); return; }
        int shortage = Math.Min(99, Math.Max(0, pending.InventoryTarget - data.Count(material.ItemId)));
        if (shortage == 0) return;
        before = data.Count(material.ItemId);
        var result = vendor.Buy(material.ItemId, shortage, Math.Max(0, config.GilBudget - spent), config.MaxUnitPrice, data.Gil);
        if (result.Pending)
        {
            if (now >= deadline) Pause("A shop transaction is still pending. Check the shop before resuming.");
            return;
        }
        if (result.NotSold || (!result.Submitted && result.Message.Contains("budget", StringComparison.OrdinalIgnoreCase)))
        {
            // The rest of the cart may still be sold here. Reject only this item
            // at this exact shop, and continue with the other lines.
            if (vendor.Route is { } route) RejectShopItem(material.ItemId, route);
            purchaseBatch.RemoveAt(0);
            Say($"{material.Name}: {result.Message} Checking other items in this shop.");
            SetPhase(Phase.Buy, 15);
            return;
        }
        if (!result.Submitted)
        {
            if (pendingMaterialReport?.Section != null) { Pause($"Section purchase could not be submitted: {result.Message}"); return; }
            BlockRoot(result.Message); return;
        }
        // Reserve submitted price immediately, even if confirmation is cancelled or delayed.
        spent += result.Cost;
        purchaseExpected = checked(before + result.Quantity);
        Say($"{material.Name}: {result.Message} ({purchaseBatch.Count} shopping line(s) remaining.)");
        SetPhase(Phase.WaitBuy, 25);
    }

    private void WaitBuy(DateTime now)
    {
        if (pending?.Material is not { } item || purchaseBatch.Count == 0) { BlockRoot("Purchase target lost."); return; }
        if (data.Count(item.ItemId) >= purchaseExpected && vendor.Ready && !vendor.TransactionPending)
        {
            Say($"Inventory confirmed purchase of {item.Name}.");
            // If a stack limit split a line, NextPurchase keeps that line active.
            // Otherwise it advances to the next line without closing the shop.
            if (!NextPurchase()) { FinishShoppingVisit(); return; }
            SetPhase(Phase.Buy, 15);
            return;
        }
        if (now >= deadline) Pause("Purchase was not fully confirmed. Check shop confirmation, inventory and gil before resuming.");
    }
    private void MarketLineFailed(string why)
    {
        if (pending?.Material is { } item)
        {
            if (discountLines.ContainsKey(item.ItemId)) discountDeclined.Add(item.ItemId);
            else marketFailed.Add(item.ItemId);
        }
        if (purchaseBatch.Count > 0) purchaseBatch.RemoveAt(0);
        market.Reset();
        Say(why);
        SetPhase(Phase.MarketSearch, 20);
    }

    private void SearchMarket(DateTime now)
    {
        if (!NextPurchase()) { FinishShoppingVisit(); return; }
        if (!config.AutoMarket || MarketBudget <= 0) { RejectVendor("Market buying disabled or budget exhausted."); return; }
        if (pending?.Material is not { } item) { RejectVendor("Market target lost."); return; }
        if (!market.Ready) { status = "Waiting for the verified Market Board window."; if (now >= deadline) RejectVendor("Market Board closed or ownership lost."); return; }
        if (marketLine != item.ItemId) { marketLine = item.ItemId; marketExtraUsed = 0; }
        if (market.Search(item.ItemId, item.Name, now))
        {
            Say($"Searching the Market Board for {item.Name} (item {item.ItemId}).");
            SetPhase(Phase.WaitMarket, 30);
            return;
        }
        if (status != market.SearchStatus) Say(market.SearchStatus);
        if (now >= deadline) MarketLineFailed($"Could not start market search for {item.Name}: {market.SearchStatus}");
    }

    private void WaitMarket(DateTime now)
    {
        if (pending?.Material is not { } item) { RejectVendor("Market target lost."); return; }
        if (!market.ResultsReady(now))
        {
            if (status != market.SearchStatus) Say(market.SearchStatus);
            if (now >= deadline) MarketLineFailed($"Market Board search for {item.Name} timed out: {market.SearchStatus}");
            return;
        }
        int have = data.Count(item.ItemId);
        int shortage = Math.Max(0, pending.InventoryTarget - have);
        if (shortage == 0) { market.Reset(); SetPhase(Phase.MarketSearch, 20); return; }
        if (!config.AutoMarket || data.EmptySlots == 0)
        { Pause("Market purchasing disabled or inventory full. Check settings and resume."); return; }
        var live = market.Offers(now);
        long purchaseBudget = MarketBudget;
        var discount = discountLines.GetValueOrDefault(item.ItemId);
        if (discount != null)
        {
            purchaseBudget = Math.Min(purchaseBudget, discount.SpendCap - discountSpent.GetValueOrDefault(item.ItemId));
            // Even if the rest sells while we purchase, no individual stack
            // may cost more than the equivalent required NPC units.
            live = live.Where(o => o.Cost <= (long)discount.VendorUnitPrice * Math.Min(shortage, o.Quantity)).ToArray();
        }
        var offers = MarketSelection.Choose(live, item.ItemId, shortage,
            Math.Max(0, config.MarketMaxExtra - marketExtraUsed), purchaseBudget, config.MarketMaxUnitPrice);
        if (offers.Count == 0)
        {
            if (discount != null)
            {
                MarketLineFailed($"Live Market Board price for {item.Name} no longer beats the NPC total within your limits. Using vendor instead.");
                return;
            }
            if (live.Count == 0)
            {
                if (now >= deadline) MarketLineFailed($"No purchasable live listings for {item.Name}: {market.SearchStatus}");
                else if (status != market.SearchStatus) Say(market.SearchStatus);
                return;
            }
            var lowest = live.MinBy(x => (x.Cost + x.Quantity - 1) / x.Quantity)!;
            MarketLineFailed($"Market limits prevented buying {item.Name}: need {shortage}, {live.Count} listings; lowest tax-inclusive unit price {(lowest.Cost + lowest.Quantity - 1) / lowest.Quantity:N0} gil, stack {lowest.Quantity}, limit {config.MarketMaxUnitPrice:N0}/unit, remaining budget {MarketBudget:N0}, extra stack allowance {Math.Max(0, config.MarketMaxExtra - marketExtraUsed)}.");
            return;
        }
        var offer = offers[0];
        before = have;
        long budget = purchaseBudget;
        if (!market.Purchase(offer, now, shortage, Math.Max(0, config.MarketMaxExtra - marketExtraUsed), budget, config.MarketMaxUnitPrice))
        {
            // No action has been sent yet. Give the game time to finish
            // rendering, and don't deduct gil for an unselected listing.
            if (status != market.PurchaseStatus) Say(market.PurchaseStatus);
            if (now >= deadline) Pause($"Market purchase was not started for {item.Name}: {market.PurchaseStatus}");
            return;
        }
        // The row click can trigger a purchase immediately if confirmation
        // is disabled in-game. Reserve its full cost once, never retry it.
        spent += offer.Cost; marketSpent += offer.Cost;
        if (discount != null) discountSpent[item.ItemId] = discountSpent.GetValueOrDefault(item.ItemId) + offer.Cost;
        marketExtraUsed += Math.Max(0, offer.Quantity - shortage);
        purchaseExpected = checked(have + offer.Quantity);
        Say(market.PurchaseStatus);
        SetPhase(Phase.WaitMarketBuy, 30);
    }

    private void WaitMarketBuy(DateTime now)
    {
        if (pending?.Material is not { } item) { Pause("Market purchase target lost. Check inventory."); return; }
        if (market.PurchaseMismatch)
        { Pause($"Unexpected Market Board purchase request for {item.Name}. Check inventory and gil; no automatic retry."); return; }
        if (market.Confirmed && data.Count(item.ItemId) >= purchaseExpected)
        {
            Say($"Market purchase confirmed: {item.Name}.");
            market.Reset();
            SetPhase(Phase.MarketSearch, 20);
            return;
        }
        market.AdvancePurchase(now, config.AutoMarket && spent <= config.GilBudget && marketSpent <= config.MarketBudget, data.Gil);
        if (status != market.PurchaseStatus) Say(market.PurchaseStatus);
        if (now >= deadline) Pause($"Market purchase for {item.Name} was not confirmed: {market.PurchaseStatus} Check inventory and gil before resuming; no automatic retry.");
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
        RefreshRetainers();
        if (config.AutoRetainers && retainerReady && waitingMaterialReport?.Targets.Any(t => RetainerCount(t.ItemId) > 0) == true)
        { phase = Phase.Plan; return; }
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
        var planner = new Planner(config.AllowOtherCrafts ? data.AllRecipes : data.Recipes, data.Count, CanBuy, CanGather, CanCraft, CanMarket);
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
            else if (!busy && !menu.SynthesisActive && root?.Id != recipe.Id && config.AutoMarket)
            {
                failedSubcrafts.Add(recipe.Id);
                StopOwned();
                Say($"Subcraft {recipe.Name} failed. Checking alternate sources, including the Market Board.");
                phase = Phase.Plan;
            }
            else BlockRoot("Artisan did not confirm a successful craft. Check gear, durability, solver and unlocks.");
        }
        else status = $"Artisan crafting {recipe.Name}…";
    }
    private void WaitTravel(DateTime now)
    {
        if (nativeTravel)
        {
            if (client.TerritoryType == travelDestination && !condition.Any(ConditionFlag.Casting, ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
            { nativeTravel = false; vendorTravel.Reset(); groundOnly = false; SetPhase(Phase.Navigate, 110); return; }
            if (now >= deadline) RejectVendor("Teleport did not reach the vendor territory.");
            return;
        }
        if (!ipc.TravelLoaded) { Pause("Lifestream unloaded during travel. Travel manually and resume."); return; }
        if (client.TerritoryType == travelDestination && !ipc.TravelBusy)
        {
            ownsTravel = false;
            vendorTravel.Reset(); groundOnly = false;
            SetPhase(Phase.Navigate, 110);
            return;
        }
        if (now >= deadline || (!ipc.TravelBusy && now - started > TimeSpan.FromSeconds(20)))
        {
            RejectVendor("Lifestream did not arrive at the vendor territory.");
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
        12 => "Leatherworker", 13 => "Weaver", 14 => "Alchemist", 15 => "Culinarian", 16 => "Miner", 17 => "Botanist", 18 => "Fisher", _ => "Other job"
    };

    private void Refresh()
    {
        if (!player.IsLoaded || !client.IsLoggedIn || condition.Any(ConditionFlag.BetweenAreas,ConditionFlag.BetweenAreas51))
        { level = 0; rows = []; if (!client.IsLoggedIn) { materialReport = null; inspectedRecipe = lastMaterialRecipe = null; } return; }
        level = data.Level;
        if (!condition.Any(ConditionFlag.Casting, ConditionFlag.OccupiedInEvent)) RefreshShopRoutes();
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
            Running, Paused, ipc.TravelLoaded, phase.ToString(), status, root?.Name ?? "—", spent, history.ToArray(), materialReport, gearCondition, repairEnabled, data.CurrentJob, menu.ReadyForJob(GameData.BlacksmithJob), shoppingVisit?.Route.Offer.NpcName ?? "", purchaseBatch.Count, shoppingVisit?.Targets.Count ?? 0, marketSpent, activeSection, priceStatus, discountLines.Values.ToArray(), retainerReady, retainerStatus, retainerItems);
    }
}

