using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using System.Numerics;

namespace ForgePath;

internal unsafe sealed class GameData(IDataManager data, IPlayerState player)
{
    internal const uint BlacksmithJob = 9;
    internal const uint CraftType = 1;
    public List<RecipeInfo> Recipes { get; } = [];
    public ShopCatalog Shops { get; } = new(data);
    public List<RecipeInfo> AllRecipes { get; } = [];
    public HashSet<uint> VendorItems { get; } = [];
    public HashSet<uint> GatherItems { get; } = [];
    public HashSet<uint> MarketBoardIds { get; } = [];
    public List<(uint Id, uint Zone, Vector3 Position)> MarketBoards { get; } = [];
    public uint VendorId { get; private set; }
    public uint VendorZone { get; private set; }
    public Vector3? VendorPosition { get; private set; }

    // The guild supplier's documented wares; always checked again against the live shop.
    private static readonly HashSet<string> VendorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Copper Ore", "Tin Ore", "Ragstone Whetstone", "Brass Ingot", "Bronze Plate",
        "Maple Lumber", "Ash Lumber", "Undyed Hempen Cloth", "Undyed Cotton Cloth",
        "Leather", "Hard Leather", "Bone Chip", "Ram Horn", "Fish Oil",
        "Jellyfish Humours", "Animal Glue", "Clove Oil"
    };

    public void Load()
    {
        Recipes.Clear(); AllRecipes.Clear(); VendorItems.Clear(); GatherItems.Clear();
        // Normal leveling notebook divisions. Recipes outside this notebook are not
        // claimed to be missing first-time log entries (e.g. master/expert recipes).
        var notebook = data.GetExcelSheet<RecipeNotebookList>();
        var recipeSheet = data.GetExcelSheet<Recipe>();
        var ids = new HashSet<uint>();
        for (uint craft = 0; craft < 8; craft++)
        for (uint division = 0; division < 40; division++)
        {
            if (!notebook.TryGetRow(craft * 40 + division, out var row)) continue;
            for (int i = 0; i < row.Count && i < row.Recipe.Count; i++)
                if (row.Recipe[i].RowId != 0) ids.Add(row.Recipe[i].RowId);
        }
        foreach (uint id in ids)
        {
            if (id > ushort.MaxValue || !recipeSheet.TryGetRow(id, out var r)) continue;
            if (r.CraftType.RowId > 7 || !r.ItemResult.IsValid || !r.RecipeLevelTable.IsValid) continue;
            int level = r.RecipeLevelTable.Value.ClassJobLevel;
            if (level is < 1 or > 100 || r.ItemResult.RowId == 0 || r.SecretRecipeBook.RowId != 0) continue;
            var needs = new List<Need>();
            for (int i = 0; i < r.Ingredient.Count; i++)
            {
                int amount = r.AmountIngredient[i];
                var item = r.Ingredient[i];
                if (amount <= 0 || item.RowId == 0 || !item.IsValid) continue;
                needs.Add(new Need(item.RowId, item.Value.Name.ToString(), amount));
            }
            if (needs.Count == 0) continue;
            var info = new RecipeInfo(id, r.ItemResult.Value.Name.ToString(), level, r.ItemResult.RowId,
                Math.Max(1, (int)r.AmountResult), needs, r.CraftType.RowId + 8);
            AllRecipes.Add(info);
            if (r.CraftType.RowId == CraftType) Recipes.Add(info);
        }
        if (Recipes.Count == 0) throw new InvalidOperationException("No normal Blacksmith notebook recipes were found. Check the game/API version.");
        try { Shops.Load(AllRecipes.SelectMany(r => r.Ingredients).Select(i => i.ItemId).ToHashSet()); }
        catch (Exception ex) { Plugin.Log.Warning($"ForgePath gil-shop index: {ex.Message}. Guild fallback remains available."); }
        try
        {
            MarketBoardIds.Clear(); MarketBoards.Clear();
            foreach (var row in data.GetExcelSheet<EObjName>(ClientLanguage.English))
                if (row.Singular.ToString().Equals("Market Board", StringComparison.OrdinalIgnoreCase))
                    MarketBoardIds.Add(row.RowId);
            foreach (var loc in data.GetExcelSheet<Lumina.Excel.Sheets.Level>())
                if (MarketBoardIds.Contains(loc.Object.RowId) && loc.Territory.RowId != 0)
                    MarketBoards.Add((loc.Object.RowId, loc.Territory.RowId, new Vector3(loc.X, loc.Y, loc.Z)));
        }
        catch (Exception ex) { Plugin.Log.Warning($"ForgePath market board index: {ex.Message}. Nearby live boards remain available."); }
        Recipes.Sort((a,b) => a.Level == b.Level ? a.Id.CompareTo(b.Id) : a.Level.CompareTo(b.Level));

        foreach (var item in data.GetExcelSheet<Item>(ClientLanguage.English))
            if (VendorNames.Contains(item.Name.ToString())) VendorItems.Add(item.RowId);
        foreach (var item in data.GetExcelSheet<GatheringItem>())
            if (item.Item.RowId != 0) GatherItems.Add(item.Item.RowId);

        // Resolve NPC and position by game data instead of hard-coding world-space coordinates.
        var npc = data.GetExcelSheet<ENpcResident>(ClientLanguage.English)
            .FirstOrDefault(x => x.Singular.ToString().Equals("Smydhaemr", StringComparison.OrdinalIgnoreCase));
        VendorId = npc.RowId != 0 ? npc.RowId : 1000996u;
        if (VendorId != 0)
        {
            foreach (var loc in data.GetExcelSheet<Lumina.Excel.Sheets.Level>())
            {
                if (loc.Object.RowId != VendorId || loc.Territory.RowId != 128) continue;
                VendorZone = loc.Territory.RowId;
                VendorPosition = new Vector3(loc.X, loc.Y, loc.Z);
                break;
            }
        }
        // Limsa Lominsa Upper Decks; if a Level entry is absent, capture the visible NPC once.
        if (VendorZone == 0) VendorZone = 128;
    }

    public bool Marketable(uint id) => data.GetExcelSheet<Item>().TryGetRow(id, out var item) &&
        !item.IsUntradable && item.ItemSearchCategory.RowId != 0;

    public IReadOnlyList<ShopTeleport> ShopTeleports()
    {
        var telepo = Telepo.Instance();
        if (telepo == null || !player.IsLoaded) return [];
        var list = telepo->UpdateAetheryteList();
        if (list == null) return [];
        var result = new List<ShopTeleport>();
        foreach (var entry in *list)
            if (entry.TerritoryId != 0 && entry.AetheryteId != 0 && entry.Ward == 0 && entry.Plot == 0 && entry.SubIndex == 0)
                result.Add(new(entry.AetheryteId, entry.SubIndex, entry.TerritoryId, entry.GilCost));
        return result;
    }
    public bool TeleportToShop(ShopTeleport route, long budget, int maxFee, out uint fee)
    {
        fee = 0;
        var current = ShopTeleports().FirstOrDefault(t => t.AetheryteId == route.AetheryteId &&
            t.SubIndex == route.SubIndex && t.Territory == route.Territory);
        if (current == null || current.Cost > maxFee || current.Cost > budget || current.Cost > Gil) return false;
        var telepo = Telepo.Instance();
        if (telepo == null || telepo->ActiveTeleportRequest || !telepo->Teleport(current.AetheryteId, current.SubIndex)) return false;
        fee = current.Cost;
        return true;
    }

    // Mount Roulette uses the player's unlocked mounts. Native availability
    // includes mount unlocks and restrictions such as city interiors.
    private const uint MountRoulette = 9;
    public bool CanMount()
    {
        var am = ActionManager.Instance();
        var area = TerritoryInfo.Instance();
        return player.IsLoaded && am != null && area != null && !area->MountsAndOrnamentsDisabled &&
            am->GetActionStatus(ActionType.GeneralAction, MountRoulette) == 0;
    }
    public bool MountUp()
    {
        var am = ActionManager.Instance();
        return CanMount() && am != null && am->UseAction(ActionType.GeneralAction, MountRoulette);
    }
    public bool CanFly()
    {
        var state = PlayerState.Instance();
        var area = TerritoryInfo.Instance();
        return player.IsLoaded && state != null && state->CanFly && area != null && !area->FlyingDisabled;
    }
    public bool TryLandOrDismount()
    {
        var am = ActionManager.Instance();
        // In flight the normal mount action attempts landing first.
        return am != null && am->UseAction(ActionType.Mount, 0);
    }

    public int LevelFor(uint jobId) => player.IsLoaded && data.GetExcelSheet<ClassJob>().TryGetRow(jobId, out var job)
        ? player.GetClassJobLevel(job) : 0;
    public int Experience => player.IsLoaded && data.GetExcelSheet<ClassJob>().TryGetRow(BlacksmithJob, out var job)
        ? player.GetClassJobExperience(job) : 0;
    public int Level => LevelFor(BlacksmithJob);
    public uint CurrentJob => player.IsLoaded ? player.ClassJob.RowId : 0;
    // Gearset IDs in the game structure are zero-based; /gearset change is one-based.
    // Never equip an unrelated job or guess at a missing gearset.
    public int ResolveGearset(uint job, int preferred)
    {
        if (!player.IsLoaded || job is < 8 or > 15) return 0;
        var module = RaptureGearsetModule.Instance();
        if (module == null) return 0;
        // A configured number is an override, otherwise find the first matching set.
        if (preferred is >= 1 and <= 100)
        {
            var entry = module->GetGearset(preferred - 1);
            if (entry != null && module->IsValidGearset(preferred - 1) && entry->ClassJob == job)
                return preferred;
        }
        for (int i = 0; i < 100; i++)
        {
            var entry = module->GetGearset(i);
            if (entry != null && module->IsValidGearset(i) && entry->ClassJob == job) return i + 1;
        }
        return 0;
    }
    public bool IsBlacksmith => CurrentJob == BlacksmithJob;
    public bool LogReady
    {
        get
        {
            var note = RecipeNote.Instance();
            return note != null && note->IsRecipeListReady;
        }
    }
    public bool Complete(uint id) => player.IsLoaded && QuestManager.IsRecipeComplete(id);
    private readonly HashSet<uint> knownUnlocked = [];
    private ulong unlockCharacter;
    public bool Eligible(RecipeInfo recipe)
    {
        if (!player.IsLoaded || recipe.Level > LevelFor(recipe.Job)) return false;
        if (unlockCharacter != player.ContentId) { knownUnlocked.Clear(); unlockCharacter = player.ContentId; }
        if (EligibleNow(recipe)) { knownUnlocked.Add(recipe.Id); return true; }
        // A job switch or closed notebook must not erase a confirmed unlock on this character.
        return knownUnlocked.Contains(recipe.Id);
    }
    public bool EligibleNow(RecipeInfo recipe)
    {
        if (!player.IsLoaded || recipe.Level > LevelFor(recipe.Job) || recipe.Id > ushort.MaxValue) return false;
        var note = RecipeNote.Instance();
        return note != null && note->IsRecipeListReady && note->IsRecipeUnlocked((ushort)recipe.Id);
    }
    public int Count(uint itemId)
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(itemId, false, false, false)
             + inventory->GetInventoryItemCount(itemId, true, false, false);
    }
    public int GearCondition
    {
        get
        {
            var inventory = InventoryManager.Instance();
            if (inventory == null) return -1;
            var equipped = inventory->GetInventoryContainer(InventoryType.EquippedItems);
            if (equipped == null) return -1;
            int lowest = int.MaxValue;
            for (int i = 0; i < equipped->Size; i++)
            {
                var item = equipped->GetInventorySlot(i);
                if (item != null && item->ItemId != 0) lowest = Math.Min(lowest, item->Condition / 300);
            }
            return lowest == int.MaxValue ? -1 : lowest;
        }
    }
    public uint Gil { get { var inv = InventoryManager.Instance(); return inv != null ? inv->GetGil() : 0; } }
    public uint EmptySlots { get { var inv = InventoryManager.Instance(); return inv != null ? inv->GetEmptySlotsInBag() : 0; } }
}
