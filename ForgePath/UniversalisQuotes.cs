using System.Net.Http;
using System.Text.Json;

namespace ForgePath;

/// <summary>Public, advisory current-world price cache. Game-thread callers
/// only poll a task; HTTP never blocks the framework. Quotes are not orders.</summary>
public sealed class UniversalisQuotes : IDisposable
{
    private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxQuoteAge = TimeSpan.FromMinutes(30);
    private readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly CancellationTokenSource cancellation = new();
    private readonly Dictionary<(uint World, uint Item), (DateTime Until, IReadOnlyList<MarketOffer> Offers)> cache = [];
    private Task<Dictionary<uint, IReadOnlyList<MarketOffer>>>? pending;
    private uint pendingWorld;
    private uint[] pendingIds = [];
    public string Status { get; private set; } = "No Universalis quote requested.";

    public UniversalisQuotes() => client.DefaultRequestHeaders.UserAgent.ParseAdd("ForgePath/0.3.7 (FFXIV material comparison)");

    public bool Ensure(uint world, IEnumerable<uint> ids, DateTime now)
    {
        if (pending != null)
        {
            if (!pending.IsCompleted) return false;
            var result = pending.IsCompletedSuccessfully ? pending.Result : new Dictionary<uint, IReadOnlyList<MarketOffer>>();
            foreach (var item in pendingIds)
                cache[(pendingWorld, item)] = (now + CacheLife, result.GetValueOrDefault(item) ?? []);
            Status = result.Values.Any(x => x.Count > 0) ? "Universalis quotes loaded (current world; live prices will be checked)." :
                "Universalis unavailable or quotes stale; using NPC prices.";
            pending = null;
        }
        if (world == 0) { Status = "Current world unavailable; using NPC prices."; return true; }
        var missing = ids.Where(id => id != 0).Distinct().Where(id => !cache.TryGetValue((world, id), out var quote) || now >= quote.Until).ToArray();
        if (missing.Length == 0) return true;
        pendingWorld = world; pendingIds = missing;
        // Sparse public item IDs only, no character information or credentials.
        pending = Fetch(world, missing, cancellation.Token);
        Status = $"Checking Universalis for {missing.Length} material price(s) on your current world.";
        return false;
    }

    public IReadOnlyList<MarketOffer> Get(uint world, uint item, DateTime now) =>
        cache.TryGetValue((world, item), out var quote) && quote.Until > now ? quote.Offers : [];

    private async Task<Dictionary<uint, IReadOnlyList<MarketOffer>>> Fetch(uint world, uint[] ids, CancellationToken token)
    {
        var result = new Dictionary<uint, IReadOnlyList<MarketOffer>>();
        // Universalis supports 100 IDs per request; use at most 50 and
        // return partial valid data on any HTTP/schema failure.
        foreach (var chunk in ids.Chunk(50))
        {
            try
            {
                string url = $"https://universalis.app/api/v2/{world}/{string.Join(",", chunk)}?listings=100&entries=0";
                using var response = await client.GetAsync(url, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                foreach (var pair in Parse(doc.RootElement, world, chunk, DateTime.UtcNow))
                    result[pair.Key] = pair.Value;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException)
            { if (token.IsCancellationRequested) break; }
        }
        return result;
    }

    public static Dictionary<uint, IReadOnlyList<MarketOffer>> Parse(JsonElement root, uint world, IEnumerable<uint> requested, DateTime now)
    {
        var allowed = requested.ToHashSet();
        var result = new Dictionary<uint, IReadOnlyList<MarketOffer>>();
        uint Number(JsonElement obj, string field) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out uint n) ? n : 0;
        bool Flag(JsonElement obj, string field) => obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.True;
        void Read(JsonElement item)
        {
            uint id = Number(item, "itemID"), rowWorld = Number(item, "worldID");
            if (item.ValueKind != JsonValueKind.Object || !allowed.Contains(id) ||
                (rowWorld != 0 && rowWorld != world) ||
                !item.TryGetProperty("lastUploadTime", out var upload) || upload.ValueKind != JsonValueKind.Number ||
                !upload.TryGetInt64(out long ms) || ms < new DateTimeOffset(now - MaxQuoteAge).ToUnixTimeMilliseconds() ||
                ms > new DateTimeOffset(now.AddMinutes(5)).ToUnixTimeMilliseconds() ||
                !item.TryGetProperty("listings", out var listings) || listings.ValueKind != JsonValueKind.Array) return;
            var offers = new List<MarketOffer>();
            ulong sequence = 0;
            foreach (var row in listings.EnumerateArray().Take(100))
            {
                if (row.ValueKind != JsonValueKind.Object || Flag(row, "onMannequin")) continue;
                uint price = Number(row, "pricePerUnit"), qty = Number(row, "quantity"), rowWorld2 = Number(row, "worldID");
                if (price == 0 || qty is 0 or > 999 || (rowWorld2 != 0 && rowWorld2 != world)) continue;
                // Synthetic IDs are local to the quote; never used to buy.
                offers.Add(new(++sequence, id, (int)qty, price, Number(row, "tax"), Flag(row, "hq")));
            }
            result[id] = offers;
        }
        if (root.ValueKind != JsonValueKind.Object) return result;
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
            foreach (var item in items.EnumerateObject()) Read(item.Value);
        else Read(root);
        return result;
    }

    public void Dispose() { cancellation.Cancel(); client.Dispose(); cancellation.Dispose(); }
}
