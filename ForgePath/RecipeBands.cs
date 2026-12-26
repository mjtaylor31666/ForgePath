namespace ForgePath;

public readonly record struct RecipeBand(int Min, int Max)
{
    public static RecipeBand ForLevel(int level)
    {
        int start = (Math.Clamp(level, 1, 100) - 1) / 5 * 5 + 1;
        return new(start, Math.Min(100, start + 4));
    }
    public bool Contains(int level) => level >= Min && level <= Max;
    public override string ToString() => $"{Min}-{Max}";
}

public sealed record SectionPlan(RecipeBand Band, IReadOnlyList<RecipeInfo> Included, IReadOnlyList<RecipeInfo> Deferred)
{
    public int EligibleCount => Included.Count + Deferred.Count;
}

public static class RecipeBands
{
    // Spend on one active notebook band; newly unlocked higher bands wait
    // until the current set of eligible unfinished recipes is exhausted.
    public static RecipeBand? Choose(IEnumerable<RecipeInfo> candidates, RecipeBand? active)
    {
        var levels = candidates.Select(r => r.Level).ToArray();
        if (active is { } current && levels.Any(current.Contains)) return current;
        return levels.Length == 0 ? null : RecipeBand.ForLevel(levels.Max());
    }

    // Produce section intermediates before recipes consuming those outputs.
    // Cycles are left to the bounded material expansion's feasibility checks.
    public static IReadOnlyList<RecipeInfo> Order(IEnumerable<RecipeInfo> recipes)
    {
        var roots = recipes.DistinctBy(r => r.Id).OrderByDescending(r => r.Level).ThenBy(r => r.Id).ToArray();
        var byResult = roots.ToLookup(r => r.ResultId);
        var active = new HashSet<uint>();
        var done = new HashSet<uint>();
        var ordered = new List<RecipeInfo>();
        void Visit(RecipeInfo recipe)
        {
            if (done.Contains(recipe.Id) || !active.Add(recipe.Id)) return;
            foreach (var need in recipe.Ingredients)
                foreach (var child in byResult[need.ItemId])
                    if (child.Id != recipe.Id) Visit(child);
            active.Remove(recipe.Id);
            if (done.Add(recipe.Id)) ordered.Add(recipe);
        }
        foreach (var root in roots) Visit(root);
        return ordered;
    }
}
