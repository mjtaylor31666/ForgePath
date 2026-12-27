using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace ForgePath;

internal sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly Vector4 good = new(0.35f, 0.81f, 0.55f, 1);
    private readonly Vector4 warn = new(0.98f, 0.74f, 0.35f, 1);
    private readonly Vector4 muted = new(0.65f, 0.68f, 0.74f, 1);
    private string search = "";
    private bool readyOnly;
    private uint? selected;
    private int sectionFilter;
    private string? settingsNotice, materialNotice;
    private int page;
    private readonly Vector4 accent = new(0.36f, 0.76f, 0.79f, 1);
    private readonly Vector4 panel = new(0.13f, 0.17f, 0.20f, 1);
    private readonly Vector4 hover = new(0.20f, 0.34f, 0.39f, 1);
    private readonly string[] pages = ["Trainer", "Crafting Log", "Materials", "Settings", "Activity"];

    public MainWindow(Plugin plugin) : base("ForgePath | Blacksmith Trainer###ForgePath")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(780, 520),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
    }

    public override void Draw()
    {
        if (plugin.InitError is { } err)
        {
            ImGui.TextColored(warn, "ForgePath could not initialize.");
            ImGui.TextWrapped(err);
            ImGui.TextWrapped("Check the Dalamud/API version and /xllog, then reload the plugin.");
            return;
        }
        var v = plugin.View;
        if (!v.LoggedIn)
        {
            ImGui.TextColored(muted, "Log into FFXIV to load your Blacksmith crafting log.");
            return;
        }

        // Independent slate-and-teal styling with a persistent navigation rail.
        ImGui.PushStyleColor(ImGuiCol.ChildBg, panel);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, panel);
        ImGui.PushStyleColor(ImGuiCol.Header, hover);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.24f, 0.42f, 0.46f, 1));
        ImGui.PushStyleColor(ImGuiCol.Button, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.24f, 0.42f, 0.46f, 1));
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, accent);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(9, 6));
        try
        {
            ImGui.TextColored(accent, "FORGEPATH");
            ImGui.SameLine();
            ImGui.TextDisabled($"Blacksmith • Lv. {v.Level} / 100");
            ImGui.SameLine();
            ImGui.TextColored(v.Running ? good : v.Paused ? warn : muted, v.Running ? "RUNNING" : v.Paused ? "PAUSED" : "IDLE");
            ImGui.Separator();
            ImGui.BeginChild("##forgepath-navigation", new Vector2(146, 0));
            ImGui.Spacing();
            for (int i = 0; i < pages.Length; i++)
            {
                string name = i == 2 && v.Materials is { Targets.Count: > 0 } m
                    ? $"Materials ({m.Targets.Count})" : pages[i];
                if (ImGui.Selectable($"{name}###nav{i}", page == i, ImGuiSelectableFlags.None, new Vector2(0, 28))) page = i;
            }
            ImGui.Separator();
            ImGui.TextDisabled("DEPENDENCIES");
            Dependency("Artisan", v.Artisan);
            Dependency("vnavmesh", v.Nav);
            Dependency("GBR", v.GatherCompatible);
            if (plugin.Config.AutoRetainers) Dependency("RetainerReach", v.RetainerReady);
            ImGui.EndChild();
            ImGui.SameLine();
            ImGui.BeginChild("##forgepath-content", new Vector2(0, 0));
            switch (page)
            {
                case 0: DrawTrainer(v); break;
                case 1: DrawLog(v); break;
                case 2: DrawMaterials(v); break;
                case 3: DrawSettings(v); break;
                case 4: DrawActivity(v); break;
            }
            ImGui.EndChild();
        }
        finally
        {
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(7);
        }
    }

    private void DrawTrainer(TrainerView v)
    {
        ImGui.Spacing();
        ImGui.TextColored(accent, "TRAINING OVERVIEW");
        ImGui.Spacing();
        ImGui.Text("Blacksmith level");
        ImGui.SameLine();
        ImGui.TextColored(good, $"{v.Level} / 100");
        ImGui.ProgressBar(Math.Clamp(v.Level / 100f, 0, 1), new Vector2(-1, 0), $"Level {v.Level}");
        ImGui.Spacing();
        ImGui.Text("Crafting log");
        ImGui.SameLine();
        ImGui.TextColored(good, $"{v.Completed:N0} / {v.Total:N0}");
        ImGui.ProgressBar(v.Total > 0 ? (float)v.Completed / v.Total : 0, new Vector2(-1, 0),
            $"{v.Total-v.Completed:N0} unfinished");
        if (v.ActiveSection is { } band)
        {
            var bandRows = v.Rows.Where(r => band.Contains(r.Recipe.Level)).ToArray();
            int complete = bandRows.Count(r => r.Complete);
            ImGui.TextColored(accent, $"Active section Lv. {band} [{complete}/{bandRows.Length}]");
            ImGui.ProgressBar(bandRows.Length > 0 ? (float)complete / bandRows.Length : 0, new Vector2(-1, 0),
                $"{bandRows.Count(r => !r.Complete && r.Eligible && r.Blocked == null)} eligible unfinished");
        }
        ImGui.TextDisabled($"Equipped job: {Trainer.JobName(v.CurrentJob)}  •  {v.Rows.Count(r => !r.Complete && r.Eligible):N0} unlocked unfinished");
        if (!v.BlacksmithNotebookReady && !v.Running) ImGui.TextDisabled("Start Trainer will switch to Blacksmith and open its notebook.");
        ImGui.Spacing();
        var budget = plugin.Config.GilBudget;
        ImGui.Text($"Materials & travel budget • {v.Spent:N0} / {budget:N0} gil");
        ImGui.ProgressBar(budget > 0 ? Math.Clamp((float)v.Spent / budget, 0, 1) : 0, new Vector2(-1, 0),
            budget > 0 ? $"{Math.Max(0, budget - v.Spent):N0} gil remaining" : "Purchases disabled (zero budget)");
        if (plugin.Config.AutoRetainers)
        {
            ImGui.TextColored(v.RetainerReady ? good : warn, $"Retainers first • {v.RetainerItems:N0} units retrieved");
            ImGui.TextWrapped(v.RetainerStatus);
        }
        if (plugin.Config.AutoMarket) ImGui.TextDisabled($"Market Board: {v.MarketSpent:N0} / {plugin.Config.MarketBudget:N0} gil (included above)");
        if (v.GearCondition >= 0)
        {
            ImGui.TextColored(v.GearCondition < plugin.Config.RepairThreshold ? warn : good,
                $"Equipped gear: {v.GearCondition}% • Artisan repair {(v.ArtisanRepairEnabled ? "enabled" : "off")}");
            ImGui.ProgressBar(Math.Clamp(v.GearCondition / 100f, 0, 1), new Vector2(-1, 0), $"{v.GearCondition}% lowest condition");
        }
        if (v.Gather && !v.GatherCompatible) ImGui.TextColored(warn, "GBR loaded but its gathering API/bridge is incompatible.");
        if (plugin.Config.UseLifestream) Dependency("Lifestream travel", v.Travel);
        if (!v.LogReady) ImGui.TextColored(warn, "Recipe data not loaded. Start Trainer will open the Crafting Log automatically.");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(v.Running ? good : v.Paused ? warn : muted, v.Running ? "RUNNING" : v.Paused ? "PAUSED" : "IDLE");
        ImGui.SameLine();
        ImGui.TextDisabled(v.Phase);
        ImGui.Text($"Current recipe: {v.Current}");
        ImGui.TextWrapped(v.Status);
        if (v.ShoppingTotal > 0)
        {
            ImGui.TextColored(accent, $"Shopping • {v.ShoppingVendor}");
            ImGui.ProgressBar((float)(v.ShoppingTotal - v.ShoppingRemaining) / v.ShoppingTotal,
                new Vector2(-1, 0), $"{v.ShoppingRemaining} / {v.ShoppingTotal} material types remaining");
        }
        if (v.Materials is { Targets.Count: > 0 } materials)
        {
            ImGui.TextColored(warn, $"{materials.Targets.Count} missing material type(s) • {materials.Label}");
            if (ImGui.Button("View materials")) page = 2;
            ImGui.SameLine();
        }
        ImGui.TextDisabled(plugin.Config.SmartQueue ? "Smart queue enabled" : "Level-priority queue");
        ImGui.Spacing();

        ImGui.BeginDisabled(v.Running || !v.Artisan || v.Level == 0);
        if (ImGui.Button(v.Paused ? "New Session" : "Start Trainer", new Vector2(135, 0)))
            plugin.Enqueue(t => t.Start());
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (v.Paused)
        {
            if (ImGui.Button("Resume", new Vector2(90, 0))) plugin.Enqueue(t => t.Resume());
        }
        else
        {
            ImGui.BeginDisabled(!v.Running);
            if (ImGui.Button("Pause", new Vector2(90, 0))) plugin.Enqueue(t => t.Pause());
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!v.Running || v.Current == "—");
        if (ImGui.Button("Skip Recipe", new Vector2(105, 0))) plugin.Enqueue(t => t.Skip());
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!v.Running && !v.Paused);
        if (ImGui.Button("End Session")) plugin.Enqueue(t => t.Stop());
        ImGui.EndDisabled();

        ImGui.Spacing();
        ImGui.BeginDisabled(v.Running || !v.LogReady);
        if (ImGui.Button("Preview next recipe")) { plugin.Enqueue(t => t.PreviewNext()); page = 2; }
        ImGui.EndDisabled();
        ImGui.TextDisabled("First-time crafts are preferred. Existing log marks are never cleared.");
        if (plugin.Config.RepeatForExperience)
            ImGui.TextWrapped("XP fallback enabled: repeat crafts only when no unfinished recipe can advance.");
    }

    private void Dependency(string title, bool loaded)
    {
        ImGui.TextColored(loaded ? good : warn, $"{(loaded ? "[OK]" : "[!]")} {title}");
    }

    private void DrawLog(TrainerView v)
    {
        ImGui.Spacing();
        ImGui.SetNextItemWidth(260);
        ImGui.InputText("Search recipes", ref search, 160);
        ImGui.SameLine();
        if (ImGui.Button("Refresh")) plugin.Enqueue(t => t.RefreshNow());
        ImGui.Checkbox("Ready only", ref readyOnly);
        ImGui.SameLine();
        var showLocked = plugin.Config.ShowLocked;
        if (ImGui.Checkbox("Show locked recipes", ref showLocked))
        { plugin.Config.ShowLocked = showLocked; plugin.Save(); }

        ImGui.SetNextItemWidth(210);
        string sectionLabel = "All level sections";
        if (sectionFilter > 0)
        {
            var selectedBand = RecipeBand.ForLevel(sectionFilter);
            var selectedRows = v.Rows.Where(r => selectedBand.Contains(r.Recipe.Level)).ToArray();
            sectionLabel = $"{selectedBand} [{selectedRows.Count(r => r.Complete)}/{selectedRows.Length}]";
        }
        if (ImGui.BeginCombo("Level section", sectionLabel))
        {
            if (ImGui.Selectable("All level sections", sectionFilter == 0)) sectionFilter = 0;
            foreach (var group in v.Rows.GroupBy(r => RecipeBand.ForLevel(r.Recipe.Level)).OrderByDescending(g => g.Key.Min))
                if (ImGui.Selectable($"{group.Key} [{group.Count(r => r.Complete)}/{group.Count()}]", sectionFilter == group.Key.Min))
                { sectionFilter = group.Key.Min; selected = null; }
            ImGui.EndCombo();
        }
        if (sectionFilter > 0)
        {
            ImGui.BeginDisabled(!v.LogReady);
            if (ImGui.Button("Preview section materials"))
            { int min = sectionFilter; plugin.Enqueue(t => t.InspectSection(min)); page = 2; }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(v.Running || v.Paused || !v.Artisan || !v.Rows.Any(r => !r.Complete && r.Eligible && RecipeBand.ForLevel(r.Recipe.Level).Min == sectionFilter));
            if (ImGui.Button("Train this section"))
            { int min = sectionFilter; plugin.Enqueue(t => t.StartSection(min)); page = 0; }
            ImGui.EndDisabled();
        }
        var list = v.Rows.Where(r => !r.Complete &&
                (sectionFilter == 0 || RecipeBand.ForLevel(r.Recipe.Level).Min == sectionFilter) &&
                (!readyOnly || r.Eligible && r.Blocked == null) &&
                (plugin.Config.ShowLocked || r.Eligible) &&
                (string.IsNullOrWhiteSpace(search) || r.Recipe.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 r.Recipe.Id.ToString().Contains(search, StringComparison.Ordinal)))
            .OrderBy(r => r.Recipe.Level).ThenBy(r => r.Recipe.Name).ToArray();
        ImGui.Text($"{list.Length:N0} shown  |  {v.Rows.Count(x => !x.Complete && x.Eligible):N0} unlocked  |  {v.Rows.Count(x => x.Blocked != null && !x.Complete):N0} skipped/blocked");
        ImGui.Spacing();

        float tableHeight = Math.Max(145, ImGui.GetContentRegionAvail().Y - 140);
        if (ImGui.BeginTable("UnfinishedRecipes", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV |
             ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable, new Vector2(0, tableHeight)))
        {
            ImGui.TableSetupColumn("Lv.", ImGuiTableColumnFlags.WidthFixed, 47f);
            ImGui.TableSetupColumn("Recipe", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 128f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in list)
            {
                ImGui.TableNextRow();
                ImGui.PushID((int)row.Recipe.Id);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Recipe.Level.ToString());
                ImGui.TableNextColumn();
                if (ImGui.Selectable(row.Recipe.Name, selected == row.Recipe.Id)) selected = row.Recipe.Id;
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.Text($"Recipe ID {row.Recipe.Id} • Makes {row.Recipe.Yield}");
                    foreach (var need in row.Recipe.Ingredients.GroupBy(x => x.ItemId))
                        ImGui.TextUnformatted($"{need.Sum(x=>x.Amount)} × {need.First().Name}");
                    if (row.Blocked != null) ImGui.TextColored(warn, row.Blocked);
                    ImGui.EndTooltip();
                }
                ImGui.TableNextColumn();
                ImGui.TextColored(row.Blocked != null ? warn : row.Eligible ? good : muted,
                    row.Blocked != null ? "Blocked" : row.Eligible ? "Unlocked" : "Locked");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        var choice = list.FirstOrDefault(r => r.Recipe.Id == selected);
        if (choice == null)
        {
            ImGui.TextDisabled("Select an unfinished recipe to view its materials.");
            return;
        }
        ImGui.TextColored(good, choice.Recipe.Name);
        ImGui.SameLine();
        ImGui.TextDisabled($"Lv. {choice.Recipe.Level}  •  Yields {choice.Recipe.Yield}");
        string materialText = string.Join("  |  ", choice.Recipe.Ingredients.GroupBy(x => x.ItemId)
            .Select(gr => $"{gr.Sum(x => x.Amount)}× {gr.First().Name}"));
        ImGui.TextWrapped(materialText);
        if (choice.Blocked != null) ImGui.TextWrapped(choice.Blocked);
        ImGui.BeginDisabled(v.Running || v.Paused || !choice.Eligible || !v.Artisan);
        if (ImGui.Button("Craft This Recipe")) plugin.Enqueue(t => t.Start(choice.Recipe.Id));
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!v.LogReady);
        if (ImGui.Button("Preview materials")) { plugin.Enqueue(t => t.InspectMaterials(choice.Recipe.Id)); page = 2; }
        ImGui.EndDisabled();
    }

    private void DrawMaterials(TrainerView v)
    {
        ImGui.TextColored(accent, "MATERIALS & PREFLIGHT");
        ImGui.TextWrapped("Missing quantities account for items already in your bags and required subcrafts.");
        if (ImGui.Button("Follow current task")) plugin.Enqueue(t => t.InspectMaterials(null));
        ImGui.SameLine();
        if (ImGui.Button("Preview next recipe")) plugin.Enqueue(t => t.PreviewNext());
        ImGui.SameLine();
        if (ImGui.Button("Refresh")) plugin.Enqueue(t => t.RefreshNow());
        if (v.Materials is not { } report)
        {
            ImGui.TextWrapped("Choose an unfinished recipe in Crafting Log, or preview the next eligible recipe.");
            return;
        }
        ImGui.Separator();
        ImGui.TextColored(good, report.Label);
        if (report.Section is { } section)
        {
            ImGui.TextDisabled($"{section.Included.Count}/{section.EligibleCount} eligible recipes in this shopping plan • {section.Deferred.Count} deferred");
            if (section.Deferred.Count > 0 && ImGui.TreeNode("Deferred recipes (unavailable materials)"))
            { foreach (var r in section.Deferred) ImGui.BulletText(r.Name); ImGui.TreePop(); }
        }
        else { ImGui.SameLine(); ImGui.TextDisabled($"Lv. {report.Recipe.Level}"); }
        if (!string.IsNullOrEmpty(v.PriceStatus)) ImGui.TextWrapped(v.PriceStatus);
        if (!v.LogReady) ImGui.TextColored(warn, "Last calculated targets; refresh after the game log loads.");
        if (report.Targets.Count == 0) ImGui.TextColored(good, report.Section is { Included.Count: 0 }
            ? "No eligible recipes have an obtainable material plan yet." : "All required materials in this plan are available.");
        if (report.Targets.Count > 0 && ImGui.BeginTable("MissingMaterials", 5,
            ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY,
            new Vector2(0, Math.Clamp(ImGui.GetContentRegionAvail().Y - 225, 125, 350))))
        {
            ImGui.TableSetupColumn("Ingredient", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Have", ImGuiTableColumnFlags.WidthFixed, 55);
            ImGui.TableSetupColumn("Missing", ImGuiTableColumnFlags.WidthFixed, 65);
            ImGui.TableSetupColumn("Target", ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthFixed, 105);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in report.Targets)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Have.ToString());
                ImGui.TableNextColumn(); ImGui.TextColored(warn, row.Missing.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Target.ToString());
                ImGui.TableNextColumn();
                var discount = row.Source == MaterialSource.Vendor ? v.Discounts?.FirstOrDefault(d => d.Target.ItemId == row.ItemId) : null;
                ImGui.TextColored(row.Source == MaterialSource.Manual ? warn : accent, discount != null ? "Market (save)" :
                    row.Source == MaterialSource.Retainer ? "RetainerReach" : row.Source == MaterialSource.Manual && row.Gatherable ? "Gather manually" : row.Source.ToString());
                if (discount != null && ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"Universalis estimate: {discount.EstimatedCost:N0} gil incl. tax");
                    ImGui.TextUnformatted($"NPC: {(long)discount.VendorUnitPrice * discount.Target.Missing:N0} gil before travel");
                    ImGui.TextUnformatted($"Live purchase cap for this material: {discount.SpendCap:N0} gil");
                    ImGui.EndTooltip();
                }
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled($"{report.Crafts.Sum(x => x.Quantity)} planned syntheses • {report.GatherTargets.Count} gatherable material types");
        if (ImGui.TreeNode("Planned crafts and intermediates"))
        {
            foreach (var craft in report.Crafts) ImGui.BulletText($"{craft.Quantity} × {craft.Recipe.Name} ({Trainer.JobName(craft.Recipe.Job)})");
            ImGui.TreePop();
        }
        ImGui.Spacing();
        ImGui.BeginDisabled(report.Targets.Count == 0 || !v.Artisan);
        if (ImGui.Button("Add list to Artisan")) plugin.Enqueue(t => t.CreateArtisanList());
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Copy Artisan list"))
        { ImGui.SetClipboardText(report.ArtisanClipboard()); materialNotice = "Copied. Artisan → Crafting Lists → Import list from clipboard."; }
        ImGui.BeginDisabled(report.GatherTargets.Count == 0);
        if (ImGui.Button("Copy GatherBuddy list"))
        { ImGui.SetClipboardText(report.GatherClipboard()); materialNotice = "Copied. GBR → Auto-Gather lists → Import from clipboard. Review and enable the imported list."; }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(report.Targets.Count == 0);
        if (ImGui.Button("Copy shopping list"))
        { ImGui.SetClipboardText(report.ShoppingClipboard()); materialNotice = "Copied missing materials and inventory targets."; }
        ImGui.EndDisabled();
        ImGui.TextWrapped("Artisan lists contain recipe IDs and quantities. GatherBuddy handles raw materials; target means total bag quantity, not extra quantity.");
        if (materialNotice != null) ImGui.TextColored(good, materialNotice);
        ImGui.TextWrapped(v.Status);
    }

    private void DrawSettings(TrainerView v)
    {
        var c = plugin.Config;
        bool changed = false;
        ImGui.Spacing();
        if (v.Running) ImGui.TextColored(warn, "Pause the trainer to change settings.");
        ImGui.BeginDisabled(v.Running);
        ImGui.TextColored(accent, "QUEUE & LEVELING");
        ImGui.SetNextItemWidth(90);
        int gearset = c.BlacksmithGearset;
        if (ImGui.InputInt("Blacksmith gearset # (0 = automatic)", ref gearset))
        { c.BlacksmithGearset = Math.Clamp(gearset, 0, 100); changed = true; }
        ImGui.TextDisabled("Save a Blacksmith gearset; ForgePath can detect it automatically.");
        int min = c.MinRecipeLevel, max = c.MaxRecipeLevel;
        ImGui.SetNextItemWidth(90);
        if (ImGui.InputInt("Minimum recipe level", ref min))
        { c.MinRecipeLevel = Math.Clamp(min, 1, c.MaxRecipeLevel); changed = true; }
        ImGui.SetNextItemWidth(90);
        if (ImGui.InputInt("Maximum recipe level", ref max))
        { c.MaxRecipeLevel = Math.Clamp(max, c.MinRecipeLevel, 100); changed = true; }
        changed |= Check("Repeat completed recipes only if blocked on XP", c.RepeatForExperience, x => c.RepeatForExperience = x);
        if (c.RepeatForExperience)
        {
            int cap = c.MaxXpRepeats;
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputInt("XP repeat limit per session", ref cap))
            { c.MaxXpRepeats = Math.Clamp(cap, 1, 500); changed = true; }
        }
        changed |= Check("Finish crafting log after reaching level 100", c.ContinueAt100, x => c.ContinueAt100 = x);
        changed |= Check("Smart queue (prefer runnable recipes near your level)", c.SmartQueue, x => c.SmartQueue = x);
        changed |= Check("Automatically skip blocked recipes", c.SkipBlocked, x => c.SkipBlocked = x);
        changed |= Check("Wait for manual materials instead of skipping", c.WaitForMissingMaterials, x => c.WaitForMissingMaterials = x);
        ImGui.TextDisabled("While waiting, Skip Recipe still advances the queue.");
        ImGui.Separator(); ImGui.TextColored(accent, "GEAR & REPAIRS");
        int repair = c.RepairThreshold;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputInt("Repair threshold (%)", ref repair))
        { c.RepairThreshold = Math.Clamp(repair, 10, 100); changed = true; }
        ImGui.TextWrapped("Artisan can repair with dark matter or a nearby repair NPC. Repair costs are separate from the vendor budget.");
        if (ImGui.Button("Enable Artisan auto-repair")) plugin.Enqueue(t => t.EnableArtisanRepair());
        ImGui.SameLine();
        ImGui.TextColored(v.ArtisanRepairEnabled ? good : warn, v.ArtisanRepairEnabled ? "Enabled" : "Off / unverified");
        ImGui.TextDisabled("This button changes Artisan's persistent repair settings.");

        ImGui.Spacing(); ImGui.Separator(); ImGui.Text("Materials");
        changed |= Check("Retrieve stored materials first (RetainerReach)", c.AutoRetainers, x => c.AutoRetainers = x);
        if (c.AutoRetainers) ImGui.TextWrapped("Requires RetainerReach and AllaganTools with scanned inventories. Uses nearby Summoning Bells; pauses if none are reachable. RetainerReach may withdraw whole stacks.");
        changed |= Check("Buy missing materials from NPC gil shops", c.AutoBuy, x => c.AutoBuy = x);
        changed |= Check("Group missing materials into shop visits", c.BatchPurchases, x => c.BatchPurchases = x);
        changed |= Check("Batch all unfinished recipes in each 5-level section", c.BatchLevelRanges, x => c.BatchLevelRanges = x);
        changed |= Check("Compare Universalis prices before buying NPC materials", c.CompareUniversalis, x => c.CompareUniversalis = x);
        if (c.CompareUniversalis) ImGui.TextWrapped("Current-world public quotes are advisory (max 30 minutes old). Live complete stacks, tax, travel and your gil limits decide whether to buy; otherwise use NPCs.");
        int budget = c.GilBudget, price = c.MaxUnitPrice;
        ImGui.SetNextItemWidth(125);
        if (ImGui.InputInt("Overall materials & travel budget (gil)", ref budget))
        { c.GilBudget = Math.Clamp(budget, 0, 100_000_000); changed = true; }
        ImGui.SetNextItemWidth(125);
        if (ImGui.InputInt("Max gil per item", ref price))
        { c.MaxUnitPrice = Math.Clamp(price, 0, 1_000_000); changed = true; }
        changed |= Check("Teleport to attuned NPC shop zones", c.AutoTeleportToShops, x => c.AutoTeleportToShops = x);
        if (c.AutoTeleportToShops)
        {
            int maxFee = c.MaxShopTeleportFee;
            ImGui.SetNextItemWidth(125);
            if (ImGui.InputInt("Maximum shop teleport fee", ref maxFee))
            { c.MaxShopTeleportFee = Math.Clamp(maxFee, 0, 10000); changed = true; }
        }
        changed |= Check("Mount for longer vendor trips", c.MountForShops, x => c.MountForShops = x);
        changed |= Check("Fly to vendors when flight is unlocked", c.FlyForShops, x => c.FlyForShops = x);
        int mountDistance = c.ShopMountDistance;
        ImGui.SetNextItemWidth(125);
        if (ImGui.InputInt("Minimum auto-mount distance (yalms)", ref mountDistance))
        { c.ShopMountDistance = Math.Clamp(mountDistance, 5, 200); changed = true; }
        ImGui.TextWrapped("Grouped shopping favors shops carrying the most missing materials. Completed and locked recipes are excluded. Each purchase is verified; teleports count toward the session budget.");
        ImGui.Separator();
        ImGui.TextColored(accent, "MARKET BOARD FALLBACK");
        changed |= Check("Use Market Board for cheaper NPC materials or as a last resort", c.AutoMarket, x => c.AutoMarket = x);
        if (c.AutoMarket)
        {
            int mb = c.MarketBudget, mp = c.MarketMaxUnitPrice, extra = c.MarketMaxExtra;
            ImGui.SetNextItemWidth(125);
            if (ImGui.InputInt("Market Board budget (gil)", ref mb))
            { c.MarketBudget = Math.Clamp(mb, 0, 100_000_000); changed = true; }
            ImGui.SetNextItemWidth(125);
            if (ImGui.InputInt("Market max gil per unit (including tax)", ref mp))
            { c.MarketMaxUnitPrice = Math.Clamp(mp, 0, 1_000_000); changed = true; }
            ImGui.SetNextItemWidth(125);
            if (ImGui.InputInt("Maximum extra units per material", ref extra))
            { c.MarketMaxExtra = Math.Clamp(extra, 0, 99); changed = true; }
            ImGui.TextWrapped("Uses live listings on your current world. Full stacks only; both budgets apply. Stops on uncertain transactions.");
        }
        changed |= Check("Gather missing raw materials with GatherBuddy Reborn", c.AutoGather, x => c.AutoGather = x);
        changed |= Check("Batch missing gatherable materials into one list", c.BatchGathering, x => c.BatchGathering = x);
        changed |= Check("Automatically craft missing materials with other crafting jobs", c.AllowOtherCrafts, x => c.AllowOtherCrafts = x);
        if (c.AllowOtherCrafts && ImGui.TreeNode("Optional crafter gearset overrides"))
        {
            if (c.OtherGearsets == null || c.OtherGearsets.Length != 8)
            { c.OtherGearsets = new int[8]; changed = true; }
            for (uint job = 8; job <= 15; job++)
            {
                if (job == 9) continue;
                int set = c.OtherGearsets[(int)(job-8)];
                ImGui.SetNextItemWidth(90);
                if (ImGui.InputInt($"{Trainer.JobName(job)} gearset #", ref set))
                { c.OtherGearsets[(int)(job-8)] = Math.Clamp(set, 0, 100); changed = true; }
            }
            ImGui.TextDisabled("0 = auto-detect a saved gearset. Job levels and unlocks still apply.");
            ImGui.TreePop();
        }
        changed |= Check("Use Lifestream for optional cross-zone travel", c.UseLifestream, x => c.UseLifestream = x);
        ImGui.TextDisabled("Optional Limsa aethernet travel. Lifestream charges are separate; ordinary shop teleports count toward the budget.");

        ImGui.Spacing(); ImGui.Separator(); ImGui.Text("Supplier");
        ImGui.Text("Smydhaemr • Limsa Lominsa Upper Decks • X:10.6 Y:15.1");
        if (ImGui.Button("Capture Nearby Supplier"))
            plugin.Enqueue(t => { t.CaptureSupplier(); plugin.Save(); });
        ImGui.SameLine();
        ImGui.TextColored(c.HasVendorPosition ? good : muted, c.HasVendorPosition ? "Position known" : "Auto-resolve / capture near NPC");
        if (ImGui.Button("Clear Skipped Recipes")) plugin.Enqueue(t => t.ClearBlocked());
        ImGui.EndDisabled();
        if (changed) { plugin.Save(); settingsNotice = "Settings saved."; }
        if (settingsNotice != null) ImGui.TextColored(good, settingsNotice);
    }

    private static bool Check(string label, bool current, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref current)) return false;
        set(current); return true;
    }

    private void DrawActivity(TrainerView v)
    {
        ImGui.Spacing();
        ImGui.Text($"{v.History.Count} recent events");
        if (v.History.Count == 0) ImGui.TextDisabled("Start the trainer to see its actions here.");
        foreach (var entry in v.History.Reverse())
        {
            ImGui.TextWrapped(entry);
            ImGui.Separator();
        }
    }
}

