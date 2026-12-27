# Verification checklist

**Current state: source reviewed and packaged; no actual C# compiler/Dalamud game installation in the creation workspace.** The following checks are provided for the first GitHub build and live validation. No successful compile or in-game support claim should be inferred before running them.

## Automated build checks

- [ ] `dotnet run --project Tests/ForgePath.Tests.csproj -c Release`: all planner, menu-handoff and material-export checks pass.
- [ ] `dotnet build ForgePath/ForgePath.csproj -c Release -p:Platform=x64`: compiles against the matching Dalamud API.
- [ ] `scripts/Build.ps1`: validates generated package includes `ForgePath.dll` and `ForgePath.json`.
- [ ] GitHub workflow completes successfully.
- [ ] Verify manifest assembly version, API level and repository URL.
- [ ] Test with the user's installed dependency versions before publishing.

## In-game acceptance tests

1. Open normal crafting log on a Blacksmith character. Open `/forgepath`. Compare level, at least ten completed checks and unfinished recipes against the real game UI. Confirm completed recipes are not shown and increasing job level changes locked status.
2. Use Craft This Recipe for an inexpensive unfinished Level 1–5 recipe with materials already on hand. Confirm only one synth is submitted to Artisan and the completion mark changes.
2a. Queue at least three inexpensive eligible recipes. Verify that after Artisan finishes and closes the crafting window, ForgePath opens the exact next recipe without a manual keypress and dispatches it once the menu is ready. Repeat after a subcraft, supplier purchase and GBR gathering task. Verify pause/stop prevent additional requests, and a blocked menu pauses after 25 seconds.
3. Select an unfinished recipe missing a low-tier item sold by Smydhaemr. Start within the Upper Decks, verify navigation targets the actual guild supplier. Confirm exactly the shortage is purchased, then the inventory is rechecked. Repeat with a zero budget and with an unrelated shop open; no purchase should be submitted.
4. Try a gatherable ingredient not sold by the supplier. Confirm GBR's temporary list contains the correct item and inventory target; existing lists restore on stop or completion. Check return to the Blacksmith gearset and craft only when inventory has increased enough.
5. Try a missing Blacksmith-made intermediate. Verify child recipe first, then parent. Use another job only with a valid saved gearset and sufficient level; verify the job switch and child output, then the Blacksmith root.
6. Test skip, pause/resume and end session during each phase. Confirm no new work is dispatched after pausing and that spending and skips are preserved on resume. In-flight external actions may finish.
7. Test with no dependency installed, incompatible GBR version, locked gathering node, full inventory, Artisan already busy, missing recipe unlock, combat and a zone transition. Confirm clear status and no repeated blind retries.
8. With manual travel, verify pause outside Upper Decks and resume at Aftcastle. If optional Lifestream is enabled, verify the Limsa/Aftcastle route and no world changes.
9. Check XP repeat limit and no-XP protection; check stop at level 100 and the optional finish-log setting.
10. Manually inspect a released custom-repository entry and test the raw repository URL in a compatible Dalamud client.

## v0.2.0 live checks
- Preview a recipe with a partial ingredient stack and at least two missing gatherables. Compare have/missing/target with the game, then confirm one GBR run reaches every target and Artisan resumes.
- Import copied Artisan JSON through Crafting Lists. Verify exact recipe IDs and subcraft quantities, no automatic start, and duplicate direct creation is rejected.
- Import the copied GBR list in Auto-Gather; verify total target quantities and that the list starts disabled.
- Force a missing, unsupported ingredient or unavailable node. Verify the queue stays on the recipe, shows the material plan and resumes once the needed items arrive. Test Skip while waiting.
- Test smart queue with several eligible recipes, then disable it and compare level-priority order.
- Enable Artisan repair from Settings on an idle Artisan; verify its persistent repair settings and test with an eligible repair source. Check low-condition warning and clear failure status if repairs are unavailable.
- Verify the redesigned navigation rail, table scrolling, progress indicators and control access at normal and larger game UI scales.

## v0.2.1 live checks
- Leave gearset overrides at zero. Select a Blacksmith recipe needing a missing lumber/cloth/leather intermediate from an unlocked crafter with a saved gearset. Gather the child's raw inputs, confirm job switch and Artisan synthesis, and verify return to Blacksmith and completion of the original root.
- Repeat with multiple required intermediate units, a recipe requiring a sibling raw item, and a manual-only ingredient. Verify the queue obtains available ingredients before waiting; no vendor purchases for a known incomplete root.
- Interrupt GBR before its targets arrive. Verify one isolated retry, then alternative source or manual hold instead of unlimited retry. Supply a nested intermediate manually while the log is closed; verify automatic reopening and resumption.
- Start outside Limsa with Lifestream disabled and a missing gatherable vendor item; verify gathering rather than a forced travel pause. Vendor-only items must remain listed.
- Test incorrect or absent gearsets, locked subcrafts, low levels, and a failed Artisan craft consuming ingredients. Verify job-matching sets only, bounded retry, and clear failure/status.

## v0.3.0 live checks
- Start while Botanist is equipped with Alchemist notebook visible; verify switching to saved Blacksmith gearset, opening correct notebook, and choosing a real eligible Blacksmith recipe. Repeat after completing a gathered/subcrafted root. Verify accurate diagnostics if no unlocked recipes remain.
- With the first-time level band completed and XP fallback on, verify a material-recovery repeat can continue rather than silently exiting. Test lower-level obtainable repeat and repeat cap.
- Pick a missing ingredient sold by a normal gil NPC other than Smydhaemr. Test a direct shop and a shop with exactly one matching named menu option. Check live confirmed price, exact item and deficit, and no purchases in exchanges or unrelated shops.
- Test an attuned remote shop with teleport enabled, no attunement, price over cap, route failure, incorrect or closed shop, and exhausted budget. Verify the trainer tries another safe shop or gathering/crafting and never buys from an unverified handler.


## v0.3.1 grouped vendor visits

- Select an unfinished recipe requiring two materials sold by the same reachable
  gil shop. Include one material also used by a required subcraft. Confirm the
  calculated targets account for stock and the full dependency tree. Start and
  verify one shop interaction, sequential purchases of both remaining quantities,
  and no shop closure until the visit ends.
- Try ingredients sold in different shops or shop menus: complete each visit before
  routing to the next. Verify travel fees, unit-price limits and session budget.
- With an already-satisfied line, verify it is skipped; for a split quantity,
  verify the same line remains active until the target is reached.
- Interrupt a transaction or close the shop while buying: the queue must not
  submit another purchase without a verified shop and confirmed inventory.
- Pause and resume after a purchase; verify remaining targets are rebuilt against
  inventory, no previously obtained material is bought again, and crafting resumes.


## v0.3.2 vendor mount and flight live checks

- Pick a vendor more than 20 yalms away in a mount-enabled outdoor area with
  flight unlocked. Confirm mounting completes before vnavmesh starts flight,
  and the shop opens only after landing and dismounting. Verify grouped purchases
  are unchanged.
- Repeat in an area with locked flight: expect mounted ground navigation. In a
  mount-disabled city, expect walking without repeated mount requests.
- Test an already-mounted character, a short trip, and both settings toggles.
- Start from another zone; check teleport, then a fresh flight/mount decision.
- Test flight path rejection and flight failure: expect ground fallback, with
  a bounded landing attempt if airborne. If landing fails, verify a safe pause
  rather than an interaction or mount/dismount loop.
- Pause or stop during travel and check existing owned-path cleanup; a paused
  character may remain mounted until the next safe approach.


## v0.3.3 live Market Board checks
- Select a recipe with a tradeable material that has no enabled NPC, gathering,
  or achievable crafting route. Confirm it appears as Market in Materials and
  reaches a real board. Check the exact current-world item and listing.
- Test a cheaper combination of full stacks versus a large inexpensive stack.
  Verify tax and both limits; reject over-budget or excessive surplus.
- Check that confirmed server purchase and inventory count are required before
  next listing, and no additional purchase is sent on timeout.
- Check disabled Market Board, free-trial and untradeable items, no listings,
  a closed board, and regular NPC/gather/subcraft precedence.


## v0.3.4 Market Board interaction regression
- Start a market fallback from 5+ yalms away, including after mounted travel. Verify navigation continues past the old 4-yalm cutoff and the character stops and dismounts before interaction.
- Stand just outside normal interaction range. Verify it closes in on foot, waits between attempts, and pauses after three unsuccessful opens. An already visible but loading board must not be interacted with again.
- Observe the item name search, exact row selection, matching listing window and verified purchase (use a small gil budget and inexpensive material). Check a second material in the same visit. Verify unrelated/ambiguous/old search rows cannot produce a purchase.
- Verify limits still reject overpriced or oversized listings; uncertain purchases must never retry automatically.

## v0.3.5 empty search regression
- Open a fresh Item Search window with Partial Match checked and no search terms. Force a missing market-only material and confirm the name appears, the real search submits, and the exact ID is selected.
- Verify stale WaitingForListings / IsPartialSearching flags do not prevent starting a search; if the name search fails, it must fall back once to a native item-ID request while the board remains open.
- Verify no purchase is submitted on a prior item, cached listing, closed board or missing server receipt. Confirm a successful purchase only after a server response and inventory increase.

## v0.3.6 purchase handoff regression
- On a live board, search for a cheap market-only material. Check the result list becomes interactive; verify the correct row is selected, the standard purchase dialog confirmed once and server receipt plus inventory increase recorded.
- Repeat with purchase confirmation disabled in the client. Observe the outgoing request without a second click. Change an item or price, close the board, display an unrelated dialog, and check another purchase is never sent.
- Test over-budget/over-stack listings and insufficient gil; Activity should explain the limit or row mismatch. A preselection failure must not reserve the cost.
- Test the normal English confirmation and a second warning/disabled button; only the verified ordinary purchase confirmation is automated. Check the remaining budget and next craft after a successful purchase.

## v0.3.7 section procurement and price comparisons
- Select an unfinished range e.g. Lv. 21–25 [15/24]. Verify only the eligible unfinished roots are planned; stock used by several recipes is reserved once; section-produced intermediates are reused before buying. A blocked or locked recipe must not inflate the shopping list.
- Preview a section and check aggregated quantities. Start automatic training: observe active range progress, grouped NPC shop visits, and rechecking after each purchase/craft. Verify higher levels unlocking do not interrupt the active section. Try a single selected recipe and disable section batching.
- Try an inexpensive NPC item with a lower market price, compare full stacks and tax and the board travel fee. Test cheaper-per-unit oversized stacks, market price changes, stale/failed quote responses, another world, and multiple discounted items sharing one market visit. Confirm no purchase uses a Universalis listing ID and no amount exceeds either gil limit. Test a partial/insufficient budget and check fallback to current recipe; vendor and market failures are logged.
- Verify UI progress, range dropdown, preview, per-material market tooltip, and combined export. Live in-game behavior and rate-limit recovery still require client validation.

## v0.3.8 RetainerReach-first validation

Offline cases: full/partial cached retainer stock, NQ-before-HQ, bag changes before retrieval, verified replan, shared section reservations, stored intermediates and nested raw ingredients.

Live client checklist (requires RetainerReach 0.11.4-compatible API, AllaganTools and a Summoning Bell):
- Scan retainers, place needed normal items on two retainers, choose an incomplete 5-level section. The Materials list separates RetainerReach pulls and residual quantities; Activity must show retrieval before any quote/purchase/gather.
- Stand by a bell; ensure a single batch withdraws from both retainers. Confirm actual bag targets and verify no extra shopping for items retrieved. Whole-stack overshoot should be accounted for by replanning live bags.
- Start with a visible bell out of range; confirm the local vnavmesh route and interaction, and pause/resume without a nearby bell. Check missing/disabled AllaganTools and incompatible API behavior.
- Test partial cache, a stale cache, full inventory, external active retrieval, and Pause/End mid-batch. No unconfirmed transaction should be followed by automated shopping. Test no-retainer-stock fallback with fresh scans.
- Confirm the same behavior for single recipe, XP repeat and cross-job subcraft; verify the crafting notebook reopens and the existing gil budget is preserved.
