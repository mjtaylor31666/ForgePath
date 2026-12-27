using System.IO.Compression;
using System.Text.Json;

namespace ForgePath;

public enum MaterialSource { Vendor, Gather, Market, Manual, Retainer }
public sealed record MaterialTarget(uint ItemId, string Name, int Have, int Missing, int Target,
    MaterialSource Source, bool Gatherable);
public sealed record PlannedCraft(RecipeInfo Recipe, int Quantity);
public sealed record MaterialReport(RecipeInfo Recipe, IReadOnlyList<MaterialTarget> Targets,
    IReadOnlyList<PlannedCraft> Crafts, SectionPlan? Section = null)
{
    public string Label => Section is { } section ? $"Blacksmith Lv. {section.Band} section" : Recipe.Name;
    // Artisan's clipboard format describes recipes, not raw ore/logs. Including
    // exactly the required subcrafts lets Artisan calculate its ingredient list.
    public string ArtisanClipboard() => JsonSerializer.Serialize(new
    {
        Name = $"ForgePath - {Label}", Recipes = Crafts.Select(x => new
        {
            ID = x.Recipe.Id, x.Quantity, ListItemOptions = new { NQOnly = false, Skipping = false }
        }),
        ExpandedList = Crafts.SelectMany(x => Enumerable.Repeat(x.Recipe.Id, x.Quantity)),
        SkipIfEnough = false, IsPremade = false
    });

    public IReadOnlyList<MaterialTarget> RetainerTargets => Targets.Where(t => t.Source == MaterialSource.Retainer).ToArray();

    public IReadOnlyList<MaterialTarget> VendorTargets => Targets.Where(t => t.Source == MaterialSource.Vendor).ToArray();

    public IReadOnlyList<MaterialTarget> MarketTargets => Targets.Where(t => t.Source == MaterialSource.Market).ToArray();

    public IReadOnlyList<MaterialTarget> GatherTargets => Targets.Where(t => t.Gatherable &&
        t.Source is MaterialSource.Gather or MaterialSource.Manual).ToArray();

    // GBR AutoGatherList.Config v6: version byte, UTF-8 JSON, gzip, base64.
    // Import creates a disabled list for the player to review/enable.
    public string GatherClipboard()
    {
        var targets = GatherTargets;
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ItemIds = targets.Select(x => x.ItemId), Quantities = targets.ToDictionary(x => x.ItemId, x => x.Target),
            PrefferedLocations = new Dictionary<uint, uint>(), EnabledItems = targets.ToDictionary(x => x.ItemId, _ => true),
            Name = $"ForgePath - {Label}", Description = "ForgePath material targets (total bag quantities)",
            FolderPath = "", Order = 0, Enabled = false, Fallback = false, RemoveCompletedItems = false
        });
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, true))
        {
            gzip.WriteByte(6);
            gzip.Write(json);
        }
        return Convert.ToBase64String(output.ToArray());
    }

    public string ShoppingClipboard() => string.Join(Environment.NewLine,
        Targets.Select(x => $"{x.Missing}x {x.Name} (have {x.Have}, target {x.Target}; {x.Source})"));
}

/// <summary>Inventory-aware expansion of one root craft. Reserves sibling ingredients
/// before descending and consumes existing stock only once across all subcrafts.</summary>
public sealed class MaterialPlanner(IReadOnlyList<RecipeInfo> recipes, Func<uint, int> count,
    Func<uint, bool> canBuy, Func<uint, bool> canGather, Func<uint, bool> gatherable, Func<RecipeInfo, bool> eligible, Func<uint, bool>? canMarket = null, Func<uint, int>? retainerCount = null)
{
    private readonly ILookup<uint, RecipeInfo> byResult = recipes.ToLookup(x => x.ResultId);
    private int expansions;

    private sealed class State
    {
        public Dictionary<uint, int> Stock = [];
        public Dictionary<uint, (Need Need, int Quantity)> Retainer = [];
        public Dictionary<uint, (Need Need, int Missing, MaterialSource Source)> Missing = [];
        public List<PlannedCraft> Crafts = [];
        public State Copy() => new() { Stock = new(Stock), Retainer = new(Retainer), Missing = new(Missing), Crafts = new(Crafts) };
        public int ManualUnits => Missing.Values.Where(x => x.Source == MaterialSource.Manual).Sum(x => x.Missing);
    }

    public MaterialReport Build(RecipeInfo root)
    {
        expansions = 0;
        var state = Expand(root, 1, new(), [], 0);
        return Report(root, state);
    }

    /// <summary>One shared inventory simulation for all unfinished roots in a
    /// five-level notebook band. Discard a root that introduces a manual
    /// dependency; never order gil materials for it or consume its stock.</summary>
    public MaterialReport? BuildSection(RecipeBand band, IEnumerable<RecipeInfo> candidates)
    {
        var ordered = RecipeBands.Order(candidates.Where(r => band.Contains(r.Level) && eligible(r)));
        if (ordered.Count == 0) return null;
        var state = new State();
        var included = new List<RecipeInfo>();
        var deferred = new List<RecipeInfo>();
        foreach (var root in ordered)
        {
            if (state.Crafts.Any(c => c.Recipe.Id == root.Id))
            { included.Add(root); continue; }
            expansions = 0;
            var trial = Expand(root, 1, state.Copy(), [], 0);
            if (trial.ManualUnits > state.ManualUnits)
            { deferred.Add(root); continue; }
            // A root's output can satisfy subsequent recipes in this same
            // section. Use the same bag stock and all subcraft leftovers.
            int stock = trial.Stock.TryGetValue(root.ResultId, out int remaining) ? remaining : Math.Max(0, count(root.ResultId));
            trial.Stock[root.ResultId] = checked(stock + Math.Max(1, root.Yield));
            state = trial;
            included.Add(root);
        }
        // An initially blocked root might have been produced as a dependency of a later root.
        foreach (var root in deferred.Where(r => state.Crafts.Any(c => c.Recipe.Id == r.Id)).ToArray())
        { deferred.Remove(root); included.Add(root); }
        return Report(included.FirstOrDefault() ?? ordered[0], state, new(band, included, deferred));
    }

    private MaterialReport Report(RecipeInfo root, State state, SectionPlan? section = null)
    {
        var targets = state.Missing.Values.Select(x =>
        {
            int have = Math.Max(0, count(x.Need.ItemId));
            int fromRetainer = state.Retainer.GetValueOrDefault(x.Need.ItemId).Quantity;
            return new MaterialTarget(x.Need.ItemId, x.Need.Name, have, x.Missing, checked(have + fromRetainer + x.Missing),
                x.Source, gatherable(x.Need.ItemId));
        }).Concat(state.Retainer.Values.Select(x =>
        {
            int have = Math.Max(0, count(x.Need.ItemId));
            return new MaterialTarget(x.Need.ItemId, x.Need.Name, have, x.Quantity,
                checked(have + x.Quantity), MaterialSource.Retainer, false);
        })).OrderBy(x => x.Source == MaterialSource.Retainer ? -1 : (int)x.Source).ThenBy(x => x.Name).ToArray();
        var grouped = state.Crafts.GroupBy(x => x.Recipe.Id)
            .Select(g => new PlannedCraft(g.First().Recipe, g.Sum(x => x.Quantity))).ToArray();
        // Repeated intermediates may acquire dependencies on a later branch.
        // Topologically order the aggregated synthesis list, not just its first occurrences.
        var byOutput = grouped.ToLookup(x => x.Recipe.ResultId);
        var visited = new HashSet<uint>();
        var active = new HashSet<uint>();
        var ordered = new List<PlannedCraft>();
        void Visit(PlannedCraft craft)
        {
            if (visited.Contains(craft.Recipe.Id) || !active.Add(craft.Recipe.Id)) return;
            foreach (var need in craft.Recipe.Ingredients)
                foreach (var dependency in byOutput[need.ItemId]) Visit(dependency);
            active.Remove(craft.Recipe.Id);
            visited.Add(craft.Recipe.Id);
            ordered.Add(craft);
        }
        foreach (var craft in grouped) Visit(craft);
        return new(root, targets, ordered, section);
    }

    private int Take(State state, uint id, int amount)
    {
        int stock = state.Stock.TryGetValue(id, out int old) ? old : Math.Max(0, count(id));
        int used = Math.Min(stock, amount);
        state.Stock[id] = stock - used;
        return amount - used;
    }

    private static void AddMissing(State state, Need need, int amount, MaterialSource source)
    {
        int previous = state.Missing.GetValueOrDefault(need.ItemId).Missing;
        state.Missing[need.ItemId] = (need, checked(previous + amount), source);
    }

    private State Expand(RecipeInfo recipe, int crafts, State state, HashSet<uint> chain, int depth)
    {
        expansions++;
        var path = new HashSet<uint>(chain) { recipe.Id };
        var deficits = recipe.Ingredients.GroupBy(x => x.ItemId)
            .Select(g => new Need(g.Key, g.First().Name, checked(g.Sum(x => x.Amount) * crafts)))
            .Select(n => (Need: n, Shortage: Take(state, n.ItemId, n.Amount))).ToArray();
        foreach (var (need, firstShortage) in deficits)
        {
            if (firstShortage == 0) continue;
            int shortage = Take(state, need.ItemId, firstShortage);
            if (shortage == 0) continue;
            // Reserve retainer quantities separately from live bags; each unit
            // can be allocated just once across the whole section/subcraft tree.
            int alreadyReserved = state.Retainer.GetValueOrDefault(need.ItemId).Quantity;
            int available = Math.Max(0, (retainerCount?.Invoke(need.ItemId) ?? 0) - alreadyReserved);
            int retrieve = Math.Min(shortage, available);
            if (retrieve > 0)
            {
                state.Retainer[need.ItemId] = (need, checked(alreadyReserved + retrieve));
                shortage -= retrieve;
            }
            if (shortage == 0) continue;
            if (canBuy(need.ItemId)) { AddMissing(state, need, shortage, MaterialSource.Vendor); continue; }
            if (canGather(need.ItemId)) { AddMissing(state, need, shortage, MaterialSource.Gather); continue; }
            State? best = null;
            // Bound depth and branch search. Cyclic or unavailable ingredients
            // remain visible as manual requirements instead of disappearing.
            if (depth < 16 && expansions < 256)
                foreach (var child in byResult[need.ItemId].Where(x => x.Yield > 0 && !path.Contains(x.Id) && eligible(x))
                             .OrderByDescending(x => x.Yield).ThenBy(x => x.Level).ThenBy(x => x.Id).Take(4))
                {
                    if (expansions >= 256) break;
                    int batches = (shortage + child.Yield - 1) / child.Yield;
                    var candidate = Expand(child, batches, state.Copy(), path, depth + 1);
                    candidate.Stock[need.ItemId] = checked(candidate.Stock.GetValueOrDefault(need.ItemId) + batches * child.Yield - shortage);
                    if (best == null || candidate.ManualUnits < best.ManualUnits) best = candidate;
                    if (best.ManualUnits == state.ManualUnits) break;
                }
            if (best != null && best.ManualUnits == state.ManualUnits) state = best;
            else if (canMarket?.Invoke(need.ItemId) == true) AddMissing(state, need, shortage, MaterialSource.Market);
            else if (best != null) state = best;
            else AddMissing(state, need, shortage, MaterialSource.Manual);
        }
        state.Crafts.Add(new(recipe, crafts));
        return state;
    }
}

