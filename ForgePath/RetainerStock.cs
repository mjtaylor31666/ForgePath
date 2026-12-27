namespace ForgePath;

public static class RetainerStock
{
    public static int Count(IReadOnlyDictionary<(uint ItemId, bool Hq), uint> stock, uint id)
        => (int)Math.Min(int.MaxValue, (long)stock.GetValueOrDefault((id, false)) + stock.GetValueOrDefault((id, true)));

    public static Dictionary<(uint ItemId, bool Hq), uint> Select(
        IEnumerable<MaterialTarget> targets, Func<uint, int> bags,
        IReadOnlyDictionary<(uint ItemId, bool Hq), uint> stock)
    {
        var result = new Dictionary<(uint ItemId, bool Hq), uint>();
        foreach (var target in targets.Where(t => t.Source == MaterialSource.Retainer).GroupBy(t => t.ItemId))
        {
            int remaining = Math.Min(target.Max(t => t.Missing), Math.Max(0, target.Max(t => t.Target) - bags(target.Key)));
            foreach (bool hq in new[] { false, true })
            {
                var key = (target.Key, hq);
                uint quantity = (uint)Math.Min(remaining, (long)stock.GetValueOrDefault(key));
                if (quantity == 0) continue;
                result[key] = quantity;
                remaining -= (int)quantity;
            }
        }
        return result;
    }
}
