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

Console.WriteLine($"{checks} planner and crafting-handoff checks passed.");
