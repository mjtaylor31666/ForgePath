namespace ForgePath;

public sealed record Need(uint ItemId, string Name, int Amount);
public sealed record RecipeInfo(uint Id, string Name, int Level, uint ResultId, int Yield, IReadOnlyList<Need> Ingredients, uint Job = 9);
public enum StepKind { Craft, Buy, Gather, Blocked }
public sealed record WorkStep(StepKind Kind, RecipeInfo? Recipe, Need? Material, int Quantity, string Message, int InventoryTarget = 0)
{
    public static WorkStep Block(string why) => new(StepKind.Blocked, null, null, 0, why);
}

/// <summary>Plans only the next safe action. Inventory is reread after every action.
/// Recursing against live stock avoids assuming a subcraft succeeded.</summary>
public sealed class Planner
{
    private readonly ILookup<uint, RecipeInfo> byResult;
    private readonly Func<uint, int> count;
    private readonly Func<uint, bool> canBuy;
    private readonly Func<uint, bool> canGather;
    private readonly Func<RecipeInfo, bool> eligible;

    public Planner(IReadOnlyList<RecipeInfo> recipes, Func<uint, int> count, Func<uint, bool> canBuy,
        Func<uint, bool> canGather, Func<RecipeInfo, bool> eligible)
    {
        this.byResult = recipes.ToLookup(x => x.ResultId); this.count = count; this.canBuy = canBuy;
        this.canGather = canGather; this.eligible = eligible;
    }

    public WorkStep Next(RecipeInfo root) => PlanCraft(root, new HashSet<uint>(), new Dictionary<uint, int>(), 0);

    private WorkStep PlanCraft(RecipeInfo recipe, HashSet<uint> chain, Dictionary<uint, int> reserved, int depth)
    {
        if (depth > 24 || !chain.Add(recipe.Id))
            return WorkStep.Block($"Circular or excessive subcraft chain at {recipe.Name}.");
        try
        {
            if (!eligible(recipe)) return WorkStep.Block($"{recipe.Name} is locked or above your Blacksmith level.");
            var needs = recipe.Ingredients.GroupBy(x => x.ItemId)
                .Select(g => new Need(g.Key, g.First().Name, g.Sum(x => x.Amount))).ToArray();
            // Protect other ingredients already available for the parent while a subcraft is planned.
            var available = new Dictionary<uint, int>(reserved);
            foreach (var need in needs)
            {
                int free = Math.Max(0, count(need.ItemId) - available.GetValueOrDefault(need.ItemId));
                available[need.ItemId] = available.GetValueOrDefault(need.ItemId) + Math.Min(free, need.Amount);
            }
            var blocked = new List<string>();
            WorkStep? nextAction = null;
            foreach (var need in needs)
            {
                int stock = Math.Max(0, count(need.ItemId) - reserved.GetValueOrDefault(need.ItemId));
                if (stock >= need.Amount) continue;
                int shortage = need.Amount - stock;
                int target = need.Amount + reserved.GetValueOrDefault(need.ItemId);

                if (canBuy(need.ItemId))
                {
                    nextAction ??= new(StepKind.Buy, null, need, Math.Min(99, shortage), $"Buy {shortage} × {need.Name}.", target);
                    continue;
                }
                if (canGather(need.ItemId))
                {
                    // GBR gather lists use absolute inventory target, not the deficit.
                    nextAction ??= new(StepKind.Gather, null, need, target, $"Gather {shortage} × {need.Name}.", target);
                    continue;
                }

                WorkStep? childAction = null;
                var childErrors = new List<string>();
                foreach (var sub in byResult[need.ItemId].Where(eligible)
                             .OrderByDescending(x => x.Yield).ThenBy(x => x.Level))
                {
                    if (chain.Contains(sub.Id)) continue;
                    // Don't reserve material that is the output of this subcraft.
                    var subReserved = new Dictionary<uint, int>(available);
                    subReserved[need.ItemId] = reserved.GetValueOrDefault(need.ItemId);
                    var next = PlanCraft(sub, chain, subReserved, depth + 1);
                    if (next.Kind != StepKind.Blocked) { childAction = next; break; }
                    childErrors.Add(next.Message);
                }
                if (childAction != null)
                {
                    nextAction ??= childAction;
                    continue;
                }
                blocked.Add($"{need.Name}: need {need.Amount}, have {stock}; no enabled vendor, gathering, or Blacksmith subcraft source.");
                blocked.AddRange(childErrors);
            }
            // Do not spend gil/gather for a recipe with a known impossible ingredient.
            if (blocked.Count > 0) return WorkStep.Block(string.Join(" | ", blocked.Distinct()));
            if (nextAction != null) return nextAction;
            return new(StepKind.Craft, recipe, null, 1, $"Craft {recipe.Name} × 1.");
        }
        finally { chain.Remove(recipe.Id); }
    }
}
