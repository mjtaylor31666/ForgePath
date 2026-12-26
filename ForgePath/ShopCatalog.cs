using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using System.Numerics;

namespace ForgePath;

/// <summary>Indexes ordinary GilShop and GilShopItem data for actual crafting
/// ingredients. Locations are read from Level, with a live-NPC fallback.</summary>
internal sealed class ShopCatalog(IDataManager data)
{
    private readonly Dictionary<uint, List<ShopOffer>> byItem = [];
    public IReadOnlyList<ShopOffer> Offers(uint id) => byItem.TryGetValue(id, out var list) ? list : [];
    public int ItemCount => byItem.Count;

    public void Load(HashSet<uint> materials)
    {
        byItem.Clear();
        var shops = data.GetExcelSheet<GilShop>();
        var stock = data.GetSubrowExcelSheet<GilShopItem>();
        var items = data.GetExcelSheet<Item>();
        var residents = data.GetExcelSheet<ENpcResident>();
        var topics = data.GetExcelSheet<TopicSelect>();
        var prehandlers = data.GetExcelSheet<PreHandler>();
        var talks = data.GetExcelSheet<CustomTalk>();
        var links = data.GetSubrowExcelSheet<CustomTalkNestHandlers>();
        var locations = data.GetExcelSheet<Lumina.Excel.Sheets.Level>()
            .Where(l => l.Type == 8 && l.Object.RowId != 0 && l.Territory.RowId != 0)
            .ToLookup(l => l.Object.RowId);
        var stockByShop = new Dictionary<uint, (uint Item, uint Price)[]>();
        foreach (var shop in stock)
        {
            var eligible = shop.Where(row => materials.Contains(row.Item.RowId))
                .Select(row => (Item: row.Item.RowId, Price: items.TryGetRow(row.Item.RowId, out var item) ? item.PriceMid : 0u))
                .Where(x => x.Price > 0).Distinct().ToArray();
            if (eligible.Length > 0) stockByShop[shop.RowId] = eligible;
        }

        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            if (!residents.TryGetRow(npc.RowId, out var resident)) continue;
            var found = new HashSet<uint>();
            var visited = new HashSet<uint>();
            void Visit(uint id, int depth)
            {
                if (depth > 6 || id == 0 || !visited.Add(id)) return;
                if (stockByShop.ContainsKey(id)) { found.Add(id); return; }
                switch (id >> 16)
                {
                    case 0x32:
                        if (topics.TryGetRow(id, out var topic))
                            foreach (var child in topic.Shop) Visit(child.RowId, depth + 1);
                        break;
                    case 0x36:
                        if (prehandlers.TryGetRow(id, out var pre)) Visit(pre.Target.RowId, depth + 1);
                        break;
                    case 0x0B:
                        if (!talks.TryGetRow(id, out var talk)) break;
                        foreach (var script in talk.Script)
                            if (stockByShop.ContainsKey(script.ScriptArg)) Visit(script.ScriptArg, depth + 1);
                        if (links.TryGetRow(talk.SpecialLinks.RowId, out var children))
                            foreach (var child in children)
                                if (stockByShop.ContainsKey(child.NestHandler.RowId)) Visit(child.NestHandler.RowId, depth + 1);
                        break;
                }
            }
            foreach (var handler in npc.ENpcData) Visit(handler.RowId, 0);
            if (found.Count == 0) continue;
            var spots = locations[npc.RowId].Select(l => (Territory: l.Territory.RowId, Position: (Vector3?)new Vector3(l.X, l.Y, l.Z)))
                .Distinct().ToArray();
            if (spots.Length == 0) spots = [(0u, null)];
            foreach (uint id in found)
            {
                if (!shops.TryGetRow(id, out var shop) || shop.FestivalId != 0) continue;
                foreach (var (item, price) in stockByShop[id])
                foreach (var (zone, pos) in spots)
                {
                    if (!byItem.TryGetValue(item, out var list)) byItem[item] = list = [];
                    list.Add(new(item, npc.RowId, id, zone, pos, resident.Singular.ToString(), shop.Name.ToString(), price));
                }
            }
        }
    }
}
