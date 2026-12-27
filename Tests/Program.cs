using ForgePath;

int checks = 0;
void Check(bool actual, string name)
{
    if (!actual) throw new Exception($"FAILED: {name}");
    Console.WriteLine($"PASS: {name}");
    checks++;
}
Need N(uint id, int n) => new(id, $"item {id}", n);
RecipeInfo R(uint id, uint output, params Need[] needs) => new(id, $"recipe {id}", 10, output, 1, needs);
Planner P(RecipeInfo[] recipes, Dictionary<uint,int>? stock=null, uint[]? sold=null, uint[]? gather=null, uint[]? locked=null)
    => new(recipes, id => (stock ?? new()).GetValueOrDefault(id), id => (sold ?? []).Contains(id),
        id => (gather ?? []).Contains(id), r => !(locked ?? []).Contains(r.Id));

var blade = R(1, 100, N(10,2), N(11,1));
var ingot = R(2, 10, N(12,3));
var complete = P([blade,ingot], new() { [10]=2,[11]=1 }).Next(blade);
Check(complete.Kind == StepKind.Craft && complete.Recipe?.Id == 1 && complete.Quantity == 1, "Craft once when all materials are on hand");

var buy = P([blade], new() { [10]=1,[11]=1 }, [10], [10]).Next(blade);
Check(buy.Kind == StepKind.Buy && buy.Quantity == 1 && buy.InventoryTarget == 2, "Supplier preferred over gather, exact deficit");

var gather = P([blade], new() { [10]=1,[11]=1 }, null, [10]).Next(blade);
Check(gather.Kind == StepKind.Gather && gather.Quantity == 2, "GBR receives desired total rather than deficit");

var child = P([blade,ingot], new() { [11]=1,[12]=3 }).Next(blade);
Check(child.Kind == StepKind.Craft && child.Recipe?.Id == 2, "Craft missing intermediate before parent");

var missing = P([blade], new() { [10]=1 }, [10]).Next(blade);
Check(missing.Kind == StepKind.Blocked && missing.Message.Contains("item 11"), "Do not spend gil on a known impossible recipe");

var duplicate = R(3, 101, N(12,2), N(12,3));
var grouped = P([duplicate], new() { [12]=4 }, [12]).Next(duplicate);
Check(grouped.Kind == StepKind.Buy && grouped.Quantity == 1 && grouped.InventoryTarget == 5, "Combine repeated ingredients");

var locked = P([blade], new() { [10]=2,[11]=1 }, locked:[1]).Next(blade);
Check(locked.Kind == StepKind.Blocked, "Locked recipes are not dispatched");

var loopA = R(4, 21, N(22,1));
var loopB = R(5, 22, N(21,1));
Check(P([loopA,loopB]).Next(loopA).Kind == StepKind.Blocked, "Reject recursive dependency cycle");

var parent = R(6, 200, N(12,2), N(10,1));
var reserve = P([parent,ingot], new() { [12]=4 }, gather:[12]).Next(parent);
Check(reserve.Kind == StepKind.Gather && reserve.Quantity == 5, "Protect materials promised to parent when gathering for a subcraft");

var bulk = R(7, 201, N(12,150));
Check(P([bulk], sold:[12]).Next(bulk).Quantity == 99, "Vendor batch capped at 99");

var alternative = R(8, 10, N(13,1));
Check(P([blade,ingot,alternative], new() { [11]=1,[13]=1 }).Next(blade).Recipe?.Id == 8, "Try viable alternative subrecipe");

var cross = new RecipeInfo(9, "other job subcraft", 10, 10, 1, [N(15,1)], Job: 8);
Check(P([blade,cross], new() { [11]=1,[15]=1 }).Next(blade).Recipe?.Job == 8, "Planner can route eligible cross-job ingredient recipes");

// Exercise the same live-inventory replanning used by the trainer.
var nestedStock = new Dictionary<uint,int> { [11] = 1 };
var live = P([blade,ingot], nestedStock, gather:[12]);
var first = live.NextRecovery(blade);
Check(first.Kind == StepKind.Gather && first.Material?.ItemId == 12 && first.InventoryTarget == 3,
    "Gather raw ingredients for a missing intermediate");
nestedStock[12] = 3;
Check(live.NextRecovery(blade).Recipe?.Id == 2, "After gathering, synthesize the missing intermediate");
nestedStock[12] = 0; nestedStock[10] = 1;
Check(live.NextRecovery(blade).Kind == StepKind.Gather, "Replan until every required intermediate is made");
nestedStock[12] = 3;
Check(live.NextRecovery(blade).Recipe?.Id == 2, "Craft second intermediate after acquiring new raw materials");
nestedStock[12] = 0; nestedStock[10] = 2;
Check(live.NextRecovery(blade).Recipe?.Id == 1, "Resume original Blacksmith recipe when all materials are present");
Check(P([blade], gather:[10]).NextRecovery(blade).Kind == StepKind.Gather,
    "Gather available materials even while an unrelated ingredient is unavailable");
Check(P([blade,ingot], new() { [12] = 3 }).NextRecovery(blade).Recipe?.Id == 2,
    "Craft available intermediate even when another root ingredient is unavailable");
Check(P([blade,ingot], gather:[12]).NextRecovery(blade).Material?.ItemId == 12,
    "Recover nested raw ingredients even when another root ingredient is unavailable");
Check(P([blade], sold:[10]).NextRecovery(blade).Kind == StepKind.Blocked,
    "Recovery does not buy for a recipe with a known impossible ingredient");
Check(P([blade], sold:[10], gather:[10]).NextRecovery(blade).Kind == StepKind.Gather,
    "Recovery can gather a vendor item rather than spend gil on an incomplete recipe");
Check(P([blade,ingot], new() { [11] = 1, [12] = 3 }).NextRecovery(blade).Recipe?.Id == 2,
    "When gathering source is unavailable, make the material instead");
Check(P([blade,cross], new() { [11] = 1, [15] = 1 }).NextRecovery(blade).Recipe?.Job == 8,
    "Recovery uses another eligible crafting job");
Check(P([loopA,loopB]).NextRecovery(loopA).Kind == StepKind.Blocked, "Recovery still rejects cycles");
// Startup regression: an XP repeat can be below the old ten-level window,
 // and missing materials must not make the trainer silently end.
var oldRecipe = new RecipeInfo(88, "low level repeat", 2, 400, 1, [N(90,1)]);
var newerRecipe = new RecipeInfo(89, "near-level repeat", 28, 401, 1, [N(91,1)]);
Check(QueueSelection.Repeat([newerRecipe,oldRecipe], P([oldRecipe,newerRecipe], new(){[90]=1}), true)?.Id == 88,
    "Find a viable lower-level XP recipe instead of ending session");
Check(QueueSelection.Repeat([newerRecipe], P([newerRecipe]), true)?.Id == 89,
    "Keep an XP recipe queued for material recovery when no complete route exists");
Check(QueueSelection.Repeat([newerRecipe], P([newerRecipe]), false) == null,
    "Respect disabling manual-material recovery for blocked repeats");
var localOffer = new ShopOffer(12, 100, 262144, 128, new System.Numerics.Vector3(1,2,3), "Local", "Buy", 20);
var farOffer = localOffer with { NpcId = 101, Territory = 200, Price = 10 };
var remote = new ShopRoute(farOffer, new ShopTeleport(5, 0, 200, 50), 100);
var nearby = new ShopRoute(localOffer, null, 10);
Check(ShopSelection.Choose([remote,nearby], 100, 100)?.Offer.NpcId == 100,
    "Prefer reachable local NPC gil shop over paid teleport");
Check(ShopSelection.Choose([remote], 59, 100) == null,
    "Shop travel and item must fit the remaining gil budget");
Check(ShopSelection.Choose([remote], 60, 100)?.Offer.NpcId == 101,
    "Select attuned remote gil shop when affordable");
Check(ShopSelection.Choose([nearby], 100, 19) == null, "Respect maximum unit price for vendor routing");
var t = DateTime.UnixEpoch;
var handoff = new MenuHandoff();
handoff.Begin(t, TimeSpan.FromSeconds(25));
Check(handoff.Poll(t, true, false) == MenuAction.Open, "Closed crafting log requests an automatic open");
Check(handoff.Poll(t.AddMilliseconds(350), true, false) == MenuAction.Wait, "Opening is throttled while the log loads");
Check(handoff.Poll(t.AddSeconds(2), true, false) == MenuAction.Open, "A log that failed to open is retried");
Check(handoff.Poll(t.AddSeconds(3), false, true) == MenuAction.Wait, "Busy synthesis blocks dispatch even if the log exists");
Check(handoff.Poll(t.AddSeconds(4), true, true) == MenuAction.Wait, "Require two ready observations before dispatch");
Check(handoff.Poll(t.AddSeconds(4.35), true, true) == MenuAction.Ready, "Ready exact recipe allows Artisan dispatch");
handoff.Begin(t.AddSeconds(5), TimeSpan.FromSeconds(25));
Check(handoff.Poll(t.AddSeconds(5), true, false) == MenuAction.Open, "A new task opens its own recipe without inheriting previous readiness");
Check(handoff.Poll(t.AddSeconds(6), true, true) == MenuAction.Wait, "New recipe must settle before sending");
Check(handoff.Poll(t.AddSeconds(7), false, true) == MenuAction.Wait, "Intervening busy state resets readiness");
Check(handoff.Poll(t.AddSeconds(8), true, true) == MenuAction.Wait, "Resume requires fresh stable readiness");
Check(handoff.Poll(t.AddSeconds(30), true, false) == MenuAction.TimedOut, "A persistently blocked menu pauses instead of retrying forever");

MaterialReport Report(RecipeInfo recipe, RecipeInfo[] recipes, Dictionary<uint,int> stock, uint[] sold, uint[] gathering)
    => new MaterialPlanner(recipes, id => stock.GetValueOrDefault(id), sold.Contains, gathering.Contains, gathering.Contains, _ => true).Build(recipe);

var both = Report(blade, [blade], new() { [10] = 1 }, [], [10,11]);
Check(both.Targets.Count == 2 && both.Targets.Single(x => x.ItemId == 10).Missing == 1 &&
    both.Targets.Single(x => x.ItemId == 10).Target == 2, "Combined gather list uses absolute inventory targets");
Check(Report(blade, [blade], new() { [10] = 2, [11] = 1 }, [], [10,11]).Targets.Count == 0, "No gather requests for ingredients already in inventory");
var reserveReport = Report(parent, [parent, ingot], new() { [12] = 4 }, [], [12]);
Check(reserveReport.Targets.Single().Target == 5 && reserveReport.Targets.Single().Missing == 1, "Material report reserves parent stock before expanding the subcraft");
var multiple = new RecipeInfo(20, "two ingots", 7, 10, 2, [N(12,3)]);
var three = R(21, 300, N(10,3), N(11,1));
var multiReport = Report(three, [three,multiple], new() { [11]=1 }, [], [12]);
Check(multiReport.Crafts.First().Recipe.Id == 20 && multiReport.Crafts.First().Quantity == 2 &&
    multiReport.Targets.Single().Target == 6, "Round up batches by yield and order intermediates before final craft");
var chooseAlternative = Report(blade, [blade,ingot,alternative], new() { [11]=1,[13]=2 }, [], []);
Check(chooseAlternative.Targets.Count == 0 && chooseAlternative.Crafts.Any(x => x.Recipe.Id == 8), "Choose viable alternative intermediate instead of unavailable raw material");
var vendorFirst = Report(blade, [blade], new() { [11]=1 }, [10], [10]);
Check(vendorFirst.Targets.Single().Source == MaterialSource.Vendor && vendorFirst.GatherTargets.Count == 0, "Known vendor materials excluded from gather export");
var manual = Report(blade, [blade], new() { [11]=1 }, [], []);
Check(manual.Targets.Single().Source == MaterialSource.Manual && manual.Targets.Single().Missing == 2, "Unsupported ingredients remain visible for manual supply");
using (var json = System.Text.Json.JsonDocument.Parse(multiReport.ArtisanClipboard()))
{
    var recipes = json.RootElement.GetProperty("Recipes");
    Check(recipes[0].GetProperty("ID").GetUInt32() == 20 && recipes[0].GetProperty("Quantity").GetInt32() == 2 &&
        recipes[1].GetProperty("ID").GetUInt32() == 21, "Artisan clipboard contains exact recipe IDs and craft counts");
}
using (var ms = new MemoryStream(Convert.FromBase64String(both.GatherClipboard())))
using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
{
    Check(gz.ReadByte() == 6, "GBR list clipboard includes version 6 header");
    using var json = System.Text.Json.JsonDocument.Parse(gz);
    var root = json.RootElement;
    Check(root.GetProperty("Quantities").GetProperty("10").GetInt32() == 2 &&
        root.GetProperty("Quantities").GetProperty("11").GetInt32() == 1 &&
        !root.GetProperty("Enabled").GetBoolean(), "GBR clipboard has exact targets and imports disabled for review");
}
// Test whole-recipe shopping against the same expanded material reports used by Trainer.
var shopReport = Report(parent, [parent, ingot], new() { [12] = 1 }, [12], []);
Check(shopReport.VendorTargets.Single().Target == 5 && shopReport.VendorTargets.Single().Missing == 4,
    "Shopping report combines directly needed and subcraft ingredients");
var multiShopReport = Report(blade, [blade, ingot], new() { [12] = 1 }, [11,12], []);
var shopTargets = multiShopReport.VendorTargets;
var sharedOther = nearby with { Offer = nearby.Offer with { ItemId = 11, Price = 5 } };
var cheaperOther = sharedOther with { Offer = sharedOther.Offer with { NpcId = 19, Price = 1 } };
var shopStock = new Dictionary<uint,int> { [12] = 1 };
var visit = ShopSelection.ChooseVisit(shopTargets, [nearby, sharedOther, cheaperOther], 200, 100, id => shopStock.GetValueOrDefault(id));
Check(visit?.Route.Offer.NpcId == 100 && visit.Targets.Count == 2, "Prefer a shared shop over a cheaper separate vendor");
Check(visit?.Targets.Single(t => t.ItemId == 12).Missing == 5 && visit.EstimatedCost == 105,
    "Buy the complete root and subcraft shortage without double-counting stock");
var remoteOther = remote with { Offer = remote.Offer with { ItemId = 11, Price = 4 } };
visit = ShopSelection.ChooseVisit(shopTargets, [nearby, remote,remoteOther], 104, 100, id => shopStock.GetValueOrDefault(id));
Check(visit?.Route.Offer.NpcId == 101 && visit.Targets.Count == 2 && visit.EstimatedCost == 104,
    "Shared remote shop saves a second visit and counts teleport fare only once");
visit = ShopSelection.ChooseVisit(shopTargets, [remote,remoteOther], 103, 100, id => shopStock.GetValueOrDefault(id));
Check(visit?.Targets.Count == 1 && visit.EstimatedCost <= 103, "Combined visit cannot exceed the session budget including travel");
Check(ShopSelection.ChooseVisit(shopTargets, [remote,remoteOther], 53, 100, id => shopStock.GetValueOrDefault(id)) == null,
    "No shop visit when travel and even one full material line are unaffordable");
var differentMenu = sharedOther with { Offer = sharedOther.Offer with { ShopId = 262145 } };
Check(ShopSelection.ChooseVisit(shopTargets, [nearby,differentMenu], 200, 100, id => shopStock.GetValueOrDefault(id))?.Targets.Count == 1,
    "Do not combine distinct shop menus at the same NPC");
Check(ShopSelection.ChooseVisit(shopTargets, [nearby,sharedOther], 200, 10, id => shopStock.GetValueOrDefault(id))?.Targets.Single().ItemId == 11,
    "Unit price limit applies to every line");
shopStock[12] = 6;
Check(ShopSelection.ChooseVisit(shopTargets, [nearby,sharedOther], 200, 100, id => shopStock.GetValueOrDefault(id))?.Targets.Single().ItemId == 11,
    "Recheck live stock instead of rebuying a material acquired since planning");
Check(ShopSelection.ChooseVisit([..shopTargets, ..shopTargets], [nearby,sharedOther,sharedOther], 200, 100, _ => 0)?.Targets.Count == 2,
    "Duplicate material requests and shop offers produce one line per item ID");
shopStock[11] = 1;
Check(ShopSelection.ChooseVisit(shopTargets, [nearby,sharedOther], 200, 100, id => shopStock.GetValueOrDefault(id)) == null,
    "No shop trip when all recipe targets are already satisfied");
// Vendor travel has explicit bounded transitions; no mount action is repeated
// merely because its cast or animation has not finished yet.
var travel = new VendorTravel();
VendorTravelAction Depart(double seconds, bool mounted = false, bool airborne = false, bool busy = false,
    bool canMount = true, bool canFly = true, float distance = 80, bool autoMount = true, bool autoFly = true)
    => travel.Depart(t.AddSeconds(seconds), autoMount, autoFly, distance, 20, mounted, airborne, busy, canMount, canFly);
Check(Depart(0, distance: 10) == VendorTravelAction.Walk, "Short vendor trips do not summon a mount");
Check(Depart(0, canMount: false) == VendorTravelAction.Walk, "Mount-restricted zones use walking");
Check(Depart(0, autoMount: false) == VendorTravelAction.Walk, "Respect disabled auto-mount setting");
Check(Depart(0, busy: true) == VendorTravelAction.Wait, "Do not summon a mount while casting or occupied");
Check(Depart(0) == VendorTravelAction.Mount, "Long vendor trip requests mount roulette once");
Check(Depart(1) == VendorTravelAction.Wait && Depart(2, busy: true) == VendorTravelAction.Wait,
    "Wait for mount confirmation instead of moving or repeating the action");
Check(Depart(3, mounted: true, busy: true) == VendorTravelAction.Wait, "Mount animation must settle before navigating");
Check(Depart(4, mounted: true) == VendorTravelAction.Fly, "Mounted vendor trip takes a flight route when unlocked");
Check(Depart(4, mounted: true, canFly: false) == VendorTravelAction.Ride, "Ride on the ground when flight is locked");
Check(Depart(4, mounted: true, autoFly: false) == VendorTravelAction.Ride, "Respect disabled vendor flight");
Check(Depart(4, mounted: true, airborne: true, distance: 5) == VendorTravelAction.Fly,
    "Already flying players may complete even a short flight approach");
Check(Depart(8) == VendorTravelAction.Walk, "Unconfirmed mount times out to walking rather than retrying indefinitely");
travel.Reset();
Check(Depart(9) == VendorTravelAction.Mount, "A new vendor visit may mount independently");
travel.MountRejected(t.AddSeconds(9));
Check(Depart(10) == VendorTravelAction.Walk, "Rejected mount action falls back to walking");
travel.BeginArrival(t.AddSeconds(20));
Check(travel.Arrive(t.AddSeconds(20), true, true, false) == VendorTravelAction.Dismount,
    "Arrival in flight requests a normal landing action");
Check(travel.Arrive(t.AddSeconds(21), true, true, false) == VendorTravelAction.Wait,
    "Landing action is throttled");
Check(travel.Arrive(t.AddSeconds(22), true, false, false) == VendorTravelAction.Dismount,
    "After landing, request dismount while still mounted");
Check(travel.Arrive(t.AddSeconds(23), false, false, true) == VendorTravelAction.Wait,
    "Dismount animation prevents interaction");
Check(travel.Arrive(t.AddSeconds(24), false, false, false) == VendorTravelAction.Wait &&
      travel.Arrive(t.AddSeconds(24.7), false, false, false) == VendorTravelAction.Interact,
    "Open shop only after confirmed and settled dismount");
travel.BeginArrival(t.AddSeconds(30));
Check(travel.Arrive(t.AddSeconds(55), true, true, false) == VendorTravelAction.TimedOut,
    "Unsuccessful landing pauses instead of looping or opening the shop airborne");
var marketOnly = new Planner([blade], _ => 0, _ => false, _ => false, _ => true, _ => true);
Check(marketOnly.Next(blade).Kind == StepKind.Market, "Market Board is a last-resort material source");
var marketVendor = new Planner([blade], _ => 0, id => id == 11, _ => false, _ => true, _ => true);
Check(marketVendor.Next(blade).Kind == StepKind.Buy, "Complete NPC vendor work before market purchases");
var marketGather = new Planner([blade], _ => 0, _ => false, id => id == 11, _ => true, _ => true);
Check(marketGather.Next(blade).Kind == StepKind.Gather, "Gather reachable material before market fallback");
var marketCraft = new Planner([blade,ingot], id => id == 12 ? 6 : 0, _ => false, _ => false, _ => true, _ => true);
Check(marketCraft.Next(blade).Kind == StepKind.Craft && marketCraft.Next(blade).Recipe?.Id == 2,
    "Craft obtainable intermediate before using market board for another ingredient");
var untradeable = new Planner([blade], _ => 0, _ => false, _ => false, _ => true, id => id == 10);
Check(untradeable.Next(blade).Kind == StepKind.Blocked, "Do not spend on a known impossible recipe");
var marketReport = new MaterialPlanner([blade], _ => 0, _ => false, _ => false, _ => false, _ => true, _ => true).Build(blade);
Check(marketReport.MarketTargets.Count == 2 && marketReport.VendorTargets.Count == 0,
    "Market Board fallback materials are listed separately in the shopping report");
MarketOffer M(ulong listing, int qty, uint price, uint tax = 0, uint id = 10) => new(listing,id,qty,price,tax);
var listings = new[] { M(1,2,50,5), M(2,3,40,6), M(3,99,1,5), M(4,5,60,15), M(5,5,1,1,11) };
var cart = MarketSelection.Choose(listings,10,5,0,500,100);
Check(cart.Count == 2 && cart.Sum(x=>x.Quantity) == 5 && cart.Sum(x=>x.Cost) == 231,
    "Choose cheapest exact complete-stack combination with tax; exclude wrong item and oversized stack");
Check(MarketSelection.Choose(listings,10,5,0,230,100).Count == 0, "Reject incomplete or over-budget market cart including tax");
Check(MarketSelection.Choose([M(100,5,100,25)],10,5,0,1000,100).Count == 0,
    "Tax-inclusive unit price cap is respected");
Check(MarketSelection.Choose([M(10,6,10,3)],10,5,0,100,100).Count == 0 &&
    MarketSelection.Choose([M(10,6,10,3)],10,5,1,100,100).Count == 1,
    "Maximum market stack overage is configurable");
Check(MarketSelection.Choose([M(10,2,10,1), M(10,2,10,1)],10,4,0,100,100).Count == 0,
    "A single listing cannot be counted twice");
var boardOpen = new MarketHandoff();
boardOpen.Begin(t);
Check(!MarketHandoff.Near(3.5f, MarketHandoff.ArrivalDistance), "Targeted Market Board at 3.5 yalms is too far to open");
Check(MarketHandoff.PathTolerance < MarketHandoff.RetryDistance && MarketHandoff.Near(2.4f, MarketHandoff.ArrivalDistance), "Market path ends inside interaction distance");
Check(boardOpen.Next(t, false, false, false, false) == MarketOpenAction.Approach, "Approach board before interacting");
Check(boardOpen.Next(t, false, false, true, true) == MarketOpenAction.Wait, "Do not open board while busy or moving");
Check(boardOpen.Next(t, false, false, false, true) == MarketOpenAction.Interact && boardOpen.Attempts == 1, "First verified board interaction");
Check(boardOpen.Next(t.AddSeconds(1), false, false, false, true) == MarketOpenAction.Wait, "Allow game interaction to settle rather than spam");
Check(boardOpen.Distance == MarketHandoff.RetryDistance && boardOpen.Next(t.AddSeconds(3), false, false, false, false) == MarketOpenAction.Approach, "Failed board opening triggers closer ground approach");
Check(boardOpen.Next(t.AddSeconds(4), false, true, false, true) == MarketOpenAction.Wait, "Visible loading board is never clicked again");
Check(boardOpen.Next(t.AddSeconds(5), true, true, true, true) == MarketOpenAction.Ready, "Ready board advances to item search despite occupied event state");
Check(boardOpen.Next(t.AddSeconds(6), false, false, false, true) == MarketOpenAction.Interact && boardOpen.Next(t.AddSeconds(9), false, false, false, true) == MarketOpenAction.Interact && boardOpen.Next(t.AddSeconds(12), false, false, false, true) == MarketOpenAction.TimedOut, "Bound board opening attempts to three");
Check(MarketHandoff.MatchRow([10u, 11u, 12u],3,11)==1 && MarketHandoff.MatchRow([10u,12u],2,11)==-1, "Choose exact item ID, not similar name");
Check(MarketHandoff.MatchRow([10u,11u],3,11)==-1 && MarketHandoff.MatchRow([11u,11u],2,11)==-1, "Reject stale mismatched and ambiguous market rows");
var query = new MarketQueryFlow();
query.Begin(t);
Check(query.Next(t, true, true, false, false, false) == MarketQueryAction.Wait, "Allow search input to settle before submission");
Check(query.Next(t.AddSeconds(1), true, true, false, false, false) == MarketQueryAction.SubmitName, "Submit market name from an open empty board without relying on native busy flags");
Check(query.Next(t.AddSeconds(2), true, true, true, false, false) == MarketQueryAction.SelectExactRow, "Select exact rendered row after visible search");
Check(query.Next(t.AddSeconds(3), true, true, false, true, false) == MarketQueryAction.Wait, "Wait for fresh offers to settle");
Check(query.Next(t.AddSeconds(4), true, true, false, true, true) == MarketQueryAction.ReadOffers, "Fresh exact listings allow purchase even without a native flag transition");
Check(query.Next(t.AddSeconds(10), false, true, true, true, true) == MarketQueryAction.Wait, "Closed board cannot produce a market purchase");
query.Begin(t);
Check(query.Next(t.AddSeconds(5), true, false, false, false, false) == MarketQueryAction.RequestExactItem, "Unresponsive text field falls back to exact item request");
Check(query.Next(t.AddSeconds(12), true, true, true, false, false) == MarketQueryAction.Wait, "Never spam repeated listing requests");
Check(query.Next(t.AddSeconds(13), true, false, false, true, true) == MarketQueryAction.ReadOffers, "Exact item fallback still requires fresh offers");
query.Begin(t);
Check(query.Next(t.AddSeconds(1), true, true, false, false, false) == MarketQueryAction.SubmitName && query.Next(t.AddSeconds(5), true, true, false, false, false) == MarketQueryAction.RequestExactItem, "Name search with no exact match invokes one exact fallback");
query.Begin(t);
query.Next(t.AddSeconds(1), true, true, false, false, false);
query.Next(t.AddSeconds(2), true, true, true, false, false);
Check(query.Next(t.AddSeconds(8), true, false, false, false, false) == MarketQueryAction.Wait && query.Next(t.AddSeconds(9), true, false, false, false, false) == MarketQueryAction.RequestExactItem, "Unanswered row selection gets one delayed exact fallback");
var purchase = M(101,2,1250,125);
Check(MarketPurchaseChecks.WithinLimits(purchase,10,2,0,2625,1313), "Verified listing fits exact quantity and tax-inclusive caps");
Check(!MarketPurchaseChecks.WithinLimits(purchase,11,2,0,2625,1313), "Do not select wrong item ID");
Check(!MarketPurchaseChecks.WithinLimits(purchase,10,1,0,2625,1313), "Do not select an oversized stack");
Check(!MarketPurchaseChecks.WithinLimits(purchase,10,2,0,2624,1313), "Do not exceed total gil");
Check(!MarketPurchaseChecks.WithinLimits(purchase,10,2,0,2625,1312), "Do not exceed tax-inclusive unit price");
Check(MarketPurchaseChecks.RowMatches("1,250","2","2,500","2,625",purchase), "Rendered row matches native listing");
Check(!MarketPurchaseChecks.RowMatches("1,251","2","2,500","2,625",purchase), "Reject changed visible unit price");
Check(!MarketPurchaseChecks.RowMatches("1,250","20","2,500","2,625",purchase), "Reject different visible stack");
Check(!MarketPurchaseChecks.RowMatches("1,250","2","2,500","2,626",purchase), "Reject changed displayed total");
Check(MarketPurchaseChecks.IsPurchasePrompt("Purchase this item for 2,625 gil?"), "Recognize standard purchase prompt");
Check(!MarketPurchaseChecks.IsPurchasePrompt("Teleport to Limsa Lominsa?"), "Do not approve unrelated dialog");
RecipeInfo InBand(uint id, int level, uint output, int yield, params Need[] ingredients) =>
    new(id, $"band recipe {id}", level, output, yield, ingredients);
var b1 = InBand(201,21,301,1,N(401,3));
var b2 = InBand(202,25,302,1,N(401,4));
var b3 = InBand(203,26,303,1,N(401,20));
var b4 = InBand(204,24,304,1,N(999,1),N(402,5));
var band21 = RecipeBand.ForLevel(25);
Check(band21 == new RecipeBand(21,25) && RecipeBand.ForLevel(26).Min == 26 && RecipeBand.ForLevel(100).Max == 100, "Crafting log five-level boundaries");
Check(RecipeBands.Choose([b1,b3],band21) == band21 && RecipeBands.Choose([b3],band21)?.Min == 26, "Finish active range before moving up");
var section = new MaterialPlanner([b1,b2,b3,b4], id=>id==401?2:0,id=>id is 401 or 402,_=>false,_=>false,_=>true).BuildSection(band21,[b1,b2,b3,b4])!;
Check(section.Section!.Included.Count == 2 && section.Section.Deferred.Count == 1, "Exclude recipes outside band and defer impossible roots");
Check(section.Targets.Single().ItemId == 401 && section.Targets.Single().Missing == 5 && section.Targets.Single().Target == 7, "Shared bag stock used only once across two recipes");
var intermediate = InBand(205,21,305,3,N(403,1));
var consumer = InBand(206,25,306,1,N(305,2));
var secondConsumer = InBand(207,23,307,1,N(305,1));
var sharedSection = new MaterialPlanner([intermediate,consumer,secondConsumer],_=>0,id=>id is 403 or 305,_=>false,_=>false,_=>true)
    .BuildSection(band21,[consumer,secondConsumer,intermediate])!;
Check(sharedSection.Section!.Included[0].Id == intermediate.Id && sharedSection.Targets.Single().ItemId == 403 &&
    sharedSection.Targets.Single().Missing == 1, "Craft an unfinished section intermediate first; reuse output instead of buying it");
Check(sharedSection.Crafts.Single(c=>c.Recipe.Id==intermediate.Id).Quantity == 1, "Do not duplicate first-time intermediate synthesis");
var quoteTarget = new MaterialTarget(10,"ore",0,5,5,MaterialSource.Vendor,false);
var quoteVendors = new[] { new VendorComparison(quoteTarget,100u) };
var discount = PriceComparison.Cheaper(quoteVendors,_=>[M(900,5,50)],0,1000,200,100);
Check(discount.Count==1 && discount[0].EstimatedCost==263 && discount[0].SpendCap==399, "Complete tax-inclusive market stack plus travel beats NPC");
Check(PriceComparison.Cheaper(quoteVendors,_=>[M(901,99,1)],5,1000,200,0).Count==0, "Cheap per-unit oversized stack is not a saving");
Check(PriceComparison.Cheaper(quoteVendors,_=>[M(902,5,99)],0,1000,200,0).Count==0, "Tax makes apparently cheaper market price more expensive");
Check(PriceComparison.Cheaper(quoteVendors,_=>[M(903,5,50)],0,1000,200,250).Count==0, "Market travel can erase savings");
var otherTarget = quoteTarget with { ItemId=11 };
var groupedDiscount = PriceComparison.Cheaper([new(quoteTarget,100),new(otherTarget,100)],
    id=>[M(id,5,60,0,id)],0,1000,200,250);
Check(groupedDiscount.Count==2, "Share a single market travel fee across the batch");
var quoteNow = DateTime.UtcNow;
long stamp = new DateTimeOffset(quoteNow).ToUnixTimeMilliseconds();
using var quoteDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {
    itemID=10,worldID=63,lastUploadTime=stamp,listings=new[]{
        new {pricePerUnit=50,quantity=5,tax=13,hq=false,onMannequin=false,worldID=63},
        new {pricePerUnit=1,quantity=99,tax=5,hq=false,onMannequin=true,worldID=63}
    } }));
var parsedQuotes = UniversalisQuotes.Parse(quoteDoc.RootElement,63,[10u],quoteNow);
Check(parsedQuotes[10].Count==1 && parsedQuotes[10][0].Cost==263, "Use current-world valid Universalis listing only");
Check(UniversalisQuotes.Parse(quoteDoc.RootElement,64,[10u],quoteNow).Count==0, "Never compare another world's price");
Check(UniversalisQuotes.Parse(quoteDoc.RootElement,63,[10u],quoteNow.AddHours(1)).Count==0, "Stale quote falls back to NPC");
// Retainer-first planning across roots, subcrafts and partial stock.
var retainerBag = new Dictionary<uint,int> { [10] = 1 };
var remoteStock = new Dictionary<(uint ItemId, bool Hq), uint> { [(10,false)] = 2, [(10,true)] = 1 };
var retainerRecipe = R(700, 800, N(10, 5));
var retainerPlanner = new MaterialPlanner([retainerRecipe], id => retainerBag.GetValueOrDefault(id),
    _ => true, _ => true, _ => true, _ => true, _ => true, id => RetainerStock.Count(remoteStock,id));
var retainerReport = retainerPlanner.Build(retainerRecipe);
Check(retainerReport.RetainerTargets.Single().Missing == 3 && retainerReport.VendorTargets.Single().Missing == 1,
    "Retainer stock is reserved before vendors/gathering/market");
var selectedPull = RetainerStock.Select(retainerReport.RetainerTargets, id => retainerBag.GetValueOrDefault(id), remoteStock);
Check(selectedPull[(10,false)] == 2 && selectedPull[(10,true)] == 1, "Retrieve NQ before HQ and only requested quantities");
retainerBag[10] = 3;
selectedPull = RetainerStock.Select(retainerReport.RetainerTargets, id => retainerBag.GetValueOrDefault(id), remoteStock);
Check(selectedPull.Count == 1 && selectedPull[(10,false)] == 1, "Live bags reduce planned retainer request");
retainerBag[10] = 4; remoteStock.Clear();
Check(retainerPlanner.Build(retainerRecipe).VendorTargets.Single().Missing == 1, "Replan verified withdrawals before buying remaining shortage");
var twoRoots = new[] { R(701, 801, N(10, 2)), R(702, 802, N(10, 2)) };
var sharedRetainers = new MaterialPlanner(twoRoots, _ => 0, _ => true, _ => false, _ => false, _ => true, null, id => id == 10 ? 3 : 0)
    .BuildSection(RecipeBand.ForLevel(10), twoRoots)!;
Check(sharedRetainers.RetainerTargets.Single().Missing == 3 && sharedRetainers.VendorTargets.Single().Missing == 1,
    "A level section cannot allocate the same retainer item twice");
var retainerChild = new MaterialPlanner([blade, ingot], id => id == 11 ? 1 : 0, _ => false, _ => false, _ => false, _ => true, null, id => id == 10 ? 2 : 0).Build(blade);
Check(retainerChild.Crafts.Count == 1 && retainerChild.RetainerTargets.Single().ItemId == 10, "Stored intermediates avoid unnecessary subcrafts");
var nestedRetainer = new MaterialPlanner([blade, ingot], id => id == 11 ? 1 : 0, _ => false, _ => false, _ => false, _ => true, null, id => id == 12 ? 6 : 0).Build(blade);
Check(nestedRetainer.RetainerTargets.Single().Missing == 6 && nestedRetainer.Crafts.Count == 2, "Scan retainer raw materials for recursive subcrafts");
Console.WriteLine($"{checks} planner, crafting-handoff and material-export checks passed.");

