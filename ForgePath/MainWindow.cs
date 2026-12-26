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
    private string? settingsNotice;

    public MainWindow(Plugin plugin) : base("ForgePath | Blacksmith Trainer###ForgePath")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(630, 470),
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

        if (ImGui.BeginTabBar("ForgePathTabs"))
        {
            if (ImGui.BeginTabItem("Trainer"))
            { DrawTrainer(v); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem($"Crafting Log ({v.Total-v.Completed})###CraftLog"))
            { DrawLog(v); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Settings"))
            { DrawSettings(v); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Activity"))
            { DrawActivity(v); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
    }

    private void DrawTrainer(TrainerView v)
    {
        ImGui.Spacing();
        ImGui.Text("BLACKSMITH LEVEL");
        ImGui.SameLine();
        ImGui.TextColored(good, $"{v.Level} / 100");
        ImGui.ProgressBar(Math.Clamp(v.Level / 100f, 0, 1), new Vector2(-1, 0), $"Level {v.Level}");
        ImGui.Spacing();
        ImGui.Text("CRAFTING LOG");
        ImGui.SameLine();
        ImGui.TextColored(good, $"{v.Completed:N0} / {v.Total:N0}");
        ImGui.ProgressBar(v.Total > 0 ? (float)v.Completed / v.Total : 0, new Vector2(-1, 0),
            $"{v.Total-v.Completed:N0} unfinished");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Text("Dependencies");
        Dependency("Artisan", v.Artisan); ImGui.SameLine();
        Dependency("vnavmesh", v.Nav); ImGui.SameLine();
        Dependency("GatherBuddy Reborn", v.Gather && v.GatherCompatible);
        if (v.Gather && !v.GatherCompatible)
            ImGui.TextColored(warn, "GBR loaded, but gather-only bridge is incompatible.");
        if (plugin.Config.UseLifestream)
            Dependency("Lifestream (optional travel)", v.Travel);
        if (!v.LogReady)
            ImGui.TextColored(warn, "Recipe data not loaded. Start Trainer will open the Crafting Log automatically.");

        ImGui.Separator();
        ImGui.TextColored(v.Running ? good : v.Paused ? warn : muted, v.Running ? "RUNNING" : v.Paused ? "PAUSED" : "IDLE");
        ImGui.SameLine();
        ImGui.TextDisabled(v.Phase);
        ImGui.Text($"Current recipe: {v.Current}");
        ImGui.TextWrapped(v.Status);
        ImGui.Text($"Vendor budget used: {v.Spent:N0} / {plugin.Config.GilBudget:N0} gil");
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

        var list = v.Rows.Where(r => !r.Complete &&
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
    }

    private void DrawSettings(TrainerView v)
    {
        var c = plugin.Config;
        bool changed = false;
        ImGui.Spacing();
        if (v.Running) ImGui.TextColored(warn, "Pause the trainer to change settings.");
        ImGui.BeginDisabled(v.Running);
        ImGui.Text("Leveling");
        ImGui.SetNextItemWidth(90);
        int gearset = c.BlacksmithGearset;
        if (ImGui.InputInt("Blacksmith gearset # (0 = manual)", ref gearset))
        { c.BlacksmithGearset = Math.Clamp(gearset, 0, 100); changed = true; }
        ImGui.TextDisabled("Required to switch back automatically after gathering.");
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
        changed |= Check("Automatically skip blocked recipes", c.SkipBlocked, x => c.SkipBlocked = x);

        ImGui.Spacing(); ImGui.Separator(); ImGui.Text("Materials");
        changed |= Check("Buy from the Blacksmiths' Guild supplier", c.AutoBuy, x => c.AutoBuy = x);
        int budget = c.GilBudget, price = c.MaxUnitPrice;
        ImGui.SetNextItemWidth(125);
        if (ImGui.InputInt("Session vendor budget (gil)", ref budget))
        { c.GilBudget = Math.Clamp(budget, 0, 100_000_000); changed = true; }
        ImGui.SetNextItemWidth(125);
        if (ImGui.InputInt("Max gil per item", ref price))
        { c.MaxUnitPrice = Math.Clamp(price, 0, 1_000_000); changed = true; }
        changed |= Check("Gather with GatherBuddy Reborn when not sold", c.AutoGather, x => c.AutoGather = x);
        changed |= Check("Allow other crafting jobs for required subcrafts", c.AllowOtherCrafts, x => c.AllowOtherCrafts = x);
        if (c.AllowOtherCrafts && ImGui.TreeNode("Other crafter gearsets"))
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
            ImGui.TextDisabled("0 = do not use this job. Existing job levels and unlocks still apply.");
            ImGui.TreePop();
        }
        changed |= Check("Use Lifestream for optional cross-zone travel", c.UseLifestream, x => c.UseLifestream = x);
        ImGui.TextDisabled("Teleport charges are not part of the vendor budget.");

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
