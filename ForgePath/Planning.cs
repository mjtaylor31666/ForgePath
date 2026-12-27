namespace ForgePath;

public sealed record Need(uint ItemId, string Name, int Amount);
public sealed record RecipeInfo(uint Id, string Name, int Level, uint ResultId, int Yield, IReadOnlyList<Need> Ingredients, uint Job = 9);
public enum StepKind { Craft, Buy, Gather, Market, Blocked, Retainer }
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
    private readonly Func<uint, bool> canMarket;
    private int expansions;

    public Planner(IReadOnlyList<RecipeInfo> recipes, Func<uint, int> count, Func<uint, bool> canBuy,
        Func<uint, bool> canGather, Func<RecipeInfo, bool> eligible, Func<uint, bool>? canMarket = null)
    {
        this.byResult = recipes.ToLookup(x => x.ResultId); this.count = count; this.canBuy = canBuy;
        this.canGather = canGather; this.eligible = eligible; this.canMarket = canMarket ?? (_ => false);
    }

    public WorkStep Next(RecipeInfo root)
    {
        expansions = 0;
        var normal = PlanCraft(root, new HashSet<uint>(), new Dictionary<uint, int>(), 0, false);
        if (normal.Kind != StepKind.Blocked) return normal;
        expansions = 0;
        return PlanCraft(root, new HashSet<uint>(), new Dictionary<uint, int>(), 0, false, true);
    }

    // Only when the complete route is blocked: make progress on independently
    // obtainable materials without spending gil on a known incomplete route.
    public WorkStep NextRecovery(RecipeInfo root)
    {
        var full = Next(root);
        expansions = 0;
        return full.Kind != StepKind.Blocked ? full :
            PlanCraft(root, new HashSet<uint>(), new Dictionary<uint, int>(), 0, true);
    }

    private WorkStep PlanCraft(RecipeInfo recipe, HashSet<uint> chain, Dictionary<uint, int> reserved, int depth, bool recoverPartial, bool marketFallback = false)
    {
        if (++expansions > 512 || depth > 24 || !chain.Add(recipe.Id))
            return WorkStep.Block($"Circular or excessive subcraft chain at {recipe.Name}.");
        try
        {
            if (!eligible(recipe)) return WorkStep.Block($"{recipe.Name} is locked or above the crafting job level or lacks a usable gearset.");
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
            WorkStep? recoveryAction = null;
            void Consider(WorkStep action)
            {
                if (nextAction == null || (nextAction.Kind == StepKind.Market && action.Kind != StepKind.Market)) nextAction = action;
                if (action.Kind is StepKind.Gather or StepKind.Craft)
                    recoveryAction ??= action;
            }
            foreach (var need in needs)
            {
                int stock = Math.Max(0, count(need.ItemId) - reserved.GetValueOrDefault(need.ItemId));
                if (stock >= need.Amount) continue;
                int shortage = need.Amount - stock;
                int target = need.Amount + reserved.GetValueOrDefault(need.ItemId);

                if (canBuy(need.ItemId))
                {
                    Consider(new(StepKind.Buy, null, need, Math.Min(99, shortage), $"Buy {shortage} × {need.Name}.", target));
                    if (!recoverPartial) continue;
                    // With a blocked root, prefer a free gathering route when present.
                }
                if (canGather(need.ItemId))
                {
                    // GBR gather lists use absolute inventory target, not the deficit.
                    Consider(new(StepKind.Gather, null, need, target, $"Gather {shortage} × {need.Name}.", target));
                    continue;
                }

                WorkStep? childAction = null;
                var childErrors = new List<string>();
                var alternatives = byResult[need.ItemId].Where(eligible)
                    .OrderByDescending(x => x.Yield).ThenBy(x => x.Level).ThenBy(x => x.Id).ToArray();
                foreach (var sub in alternatives)
                {
                    if (chain.Contains(sub.Id)) continue;
                    // Don't reserve material that is the output of this subcraft.
                    var subReserved = new Dictionary<uint, int>(available);
                    subReserved[need.ItemId] = reserved.GetValueOrDefault(need.ItemId);
                    var next = PlanCraft(sub, chain, subReserved, depth + 1, false, marketFallback);
                    if (next.Kind != StepKind.Blocked)
                    {
                        if (childAction == null || childAction.Kind == StepKind.Market) childAction = next;
                        if (next.Kind != StepKind.Market) break;
                        continue;
                    }
                    childErrors.Add(next.Message);
                }
                if (childAction != null)
                {
                    Consider(childAction);
                    // If a fully feasible child starts with a purchase, its other
                    // freely obtainable dependencies may still be recovered.
                    if (!recoverPartial || childAction.Kind != StepKind.Buy) continue;
                }
                if (recoverPartial)
                {
                    foreach (var sub in alternatives)
                    {
                        if (chain.Contains(sub.Id)) continue;
                        var subReserved = new Dictionary<uint, int>(available);
                        subReserved[need.ItemId] = reserved.GetValueOrDefault(need.ItemId);
                        var next = PlanCraft(sub, chain, subReserved, depth + 1, true);
                        if (next.Kind is StepKind.Gather or StepKind.Craft)
                        {
                            recoveryAction ??= next;
                            break;
                        }
                    }
                }
                if (childAction != null || canBuy(need.ItemId)) continue;
                if (marketFallback && !recoverPartial && canMarket(need.ItemId))
                {
                    Consider(new(StepKind.Market, null, need, shortage, $"Check market board for {shortage} × {need.Name}.", target));
                    continue;
                }
                // A partial child is not a complete source: retain the blocker.
                blocked.Add($"{need.Name}: need {need.Amount}, have {stock}; no enabled vendor, gathering, or eligible subcraft source.");
                blocked.AddRange(childErrors);
            }
            // Strict planning never spends or gathers for a known impossible recipe.
            // Recovery may gather or synthesize independently available materials.
            if (blocked.Count > 0) return recoverPartial && recoveryAction != null
                ? recoveryAction : WorkStep.Block(string.Join(" | ", blocked.Distinct()));
            if (recoverPartial && recoveryAction != null) return recoveryAction;
            if (nextAction != null) return nextAction;
            return new(StepKind.Craft, recipe, null, 1, $"Craft {recipe.Name} × 1.");
        }
        finally { chain.Remove(recipe.Id); }
    }
}

public static class QueueSelection
{
    public static RecipeInfo? Repeat(IEnumerable<RecipeInfo> candidates, Planner planner, bool allowRecovery)
    {
        var ordered = candidates.OrderByDescending(r => r.Level).ThenBy(r => r.Id).ToArray();
        // Don't arbitrarily discard lower-level recipes if nothing nearer is obtainable.
        var viable = ordered.FirstOrDefault(r => planner.Next(r).Kind != StepKind.Blocked);
        if (viable != null || !allowRecovery) return viable;
        return ordered.FirstOrDefault(r => planner.NextRecovery(r).Kind != StepKind.Blocked) ?? ordered.FirstOrDefault();
    }
}

