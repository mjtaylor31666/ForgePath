# ForgePath
**Blacksmith crafting-log trainer for FFXIV (levels 1–100)**

ForgePath is a development-stage, independently created Dalamud plugin. It reads your character's normal Blacksmith crafting notebook and plans first-time syntheses using your actual job level, recipe unlocks, crafting-log completion and inventory. It coordinates existing third-party plugins rather than implementing crafting or gathering rotations itself.

**Status:** Development source, v0.3.8.0. The C# source and build pipeline are available; check GitHub Actions for compiler/test results. Live in-game testing is still required.

## In-game interface

Enter `/forgepath` to open the window. The redesigned slate-and-teal interface uses a navigation rail, progress meters, and dedicated workspaces.

| Tab | Purpose |
|---|---|
| **Trainer** | Blacksmith level and crafting-log progress, dependency checks, current recipe, queue state and gil budget; Start, Pause, Resume, Skip, End Session. |
| **Crafting Log** | Searchable list of unfinished regular level 1–100 Blacksmith recipes, level, unlocked/locked/blocked status, ingredient details, and a button to craft a selected recipe. Completed recipes are hidden automatically. |
| **Materials** | Inventory-aware preflight for the current or selected recipe; missing items, bag targets, planned intermediates, Artisan list creation/clipboard import, GBR list import, and shopping list. |
| **Settings** | Smart queue, gear-repair threshold, optional XP repeats, spending limits, batch materials, manual-material waiting, optional travel, and supplier position capture. |
| **Activity** | Recent events and actionable failure/skip reasons. |

### Commands

- `/forgepath` — toggle window.
- `/forgepath start` — start a new trainer session.
- `/forgepath pause` / `/forgepath resume` — pause and resume without resetting the session's spending limit or skipped recipes.
- `/forgepath skip` — skip the current recipe for this session.
- `/forgepath stop` — end the session.

## Dependencies

| Plugin | Purpose |
|---|---|
| [Artisan](https://github.com/PunishXIV/Artisan) | Performs one synthesis per request, using Artisan's configured crafting solver. |
| [vnavmesh](https://github.com/awgil/ffxiv_navmesh) | Walks to the selected gil vendor in the current territory. |
| [GatherBuddy Reborn](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn) | Gathers missing supported materials using a temporary gather-only list. |
| [RetainerReach](https://github.com/XivHub/RetainerReach) + AllaganTools (InventoryTools) | Checks cached retainer item pages and batches material withdrawals before other acquisition. |
| [Lifestream](https://github.com/NightmareXIV/Lifestream) — optional | If enabled in Settings, handles teleport to Limsa and the Aftcastle aethernet connection. Ordinary attuned-zone shop teleports are handled separately, with their displayed fees reserved in the shop budget. |

ForgePath first uses GBR's documented Automation IPC v1, including AutoGather.StartList, status and stop. Older versions can use the signature-checked gather-only bridge. Gearsets and gathering jobs/areas must already be unlocked and configured.

### Material handoff and preflight
- Choose **Preview next recipe** or select an unfinished recipe in Crafting Log and choose **Preview materials**. This estimates shortages for one intended synthesis plus required intermediates, not an entire level 1–100 shopping spree.
- ForgePath searches the game’s indexed NPC gil shops, preferring reachable local shops. When a gather task is next, it can batch multiple compatible missing materials into a temporary GatherBuddy Reborn list using **total inventory targets**, wait for every target in your bags, then switch to crafting and reopen the next recipe.
- If an item cannot be sourced automatically, **Wait for manual materials** first gathers or crafts the obtainable ingredients (without buying for a known incomplete recipe), then keeps the recipe active instead of skipping; you can export, gather or supply missing items and the queue rechecks automatically. Skip Recipe remains available.
- **Add list to Artisan** uses the verified list import classes when compatible. It creates a saved recipe list without starting it, and avoids a duplicate name. **Copy Artisan list** uses Artisan's native JSON clipboard import; paste/import in Artisan → Crafting Lists. Artisan accepts recipe IDs and craft quantities, not raw ingredients. Use the list's ingredient view or GBR's Artisan import.
- **Copy GatherBuddy list** generates an Auto-Gather import (version 6, compatible with current GBR), containing gatherable shortages as absolute bag targets, excluding vendor targets. Import in GBR → Auto-Gather lists → Import from clipboard; review/enable it manually. **Copy shopping list** includes all unmet targets and sources.
- The **Enable Artisan auto-repair** button in Settings enables Artisan's persistent repair/threshold/stop-if-unrepairable settings on compatible versions; it affects Artisan outside ForgePath too. If unavailable, enable Automatic Repairs in Artisan manually. The repair feature requires dark matter and the proper crafter level or a usable nearby repair NPC. Repair charges are outside the vendor budget.

### Automatic missing-material recovery (v0.2.1)
- Keep the original recipe active while gathering raw ingredients, synthesizing required intermediates (including other eligible crafting jobs), and switching back to the original crafter. No manual Artisan list import is required for supported materials.
- After GBR stops early, retry unfinished targets once, individually where possible, then replan using alternate sources. If Artisan stops with missing materials, replan and retry the craft once rather than blindly repeating it.
- If a gil shop is unreachable, try other vendors or enabled material sources; vendor-only items remain visible until acquisition is possible. Market Board fallback was added in v0.3.3.
- Manual material waiting detects changes to nested ingredients, intermediate outputs, current territory/job and source availability. Clear session skips to retry failed sources after fixing setup.

### v0.3.0 startup and expanded gil shopping
- Starting from Botanist, Miner, or another crafter first switches to a saved Blacksmith gearset and explicitly opens the Blacksmith notebook, rather than trusting a previously opened tab. Confirmed recipe unlocks are retained per character while changing jobs; actual synthesis still checks the live recipe.
- XP fallback considers affordable recipes throughout the selected level range and keeps missing materials in the recovery queue. The Trainer displays the equipped job and unlocked unfinished count; Activity explains recipe-filter, unlock and XP cap stops.
- Standard NPC gil shops are indexed from the game's sheets, including supported direct and named-dialogue shops. The trainer tries up to eight failed offers for an item before gathering/crafting alternatives. Actual live purchases always check the NPC, shop handler, price and budget.
- Automatic attuned-zone shop teleport is on by default, capped at 1,000 gil per trip and the remaining session gil budget. Disable it in Settings if desired. No world travel, scripted shop guessing or special currency exchanges.

## Setup

1. Unlock Blacksmith at the Blacksmiths' Guild and create a Blacksmith gearset. Save gearsets for any other crafting jobs you want ForgePath to use as well.
2. Install and enable Artisan, vnavmesh and GatherBuddy Reborn; configure their settings and make sure they work individually.
3. Load ForgePath. Start Trainer will open the crafting log automatically if its recipe-unlock data is not initialized.
4. In ForgePath → Settings, leave the Blacksmith gearset number at 0 for automatic detection (or enter a specific saved set) and choose your shop/teleport gil budget and per-item price limit. Automatic attuned-zone shop travel is enabled by default, with a separate per-teleport cap.
5. Optionally begin close to **Smydhaemr**, the Blacksmiths' Guild supplier in **Limsa Lominsa Upper Decks**, roughly **X:10.6, Y:15.1** (nearest aethernet shard: **The Aftcastle**). Use **Capture Nearby Supplier** if its position isn't found in the game's location data, or to persist a verified world-space position.
6. Open the Crafting Log tab and confirm it contains your real unfinished recipes. Start with one easy recipe using **Craft This Recipe**, then test the automatic trainer.
7. Keep a valid Artisan solver, sufficiently good crafting gear, inventory space, and suitable gathering gear. You can pause to adjust equipment or supply missing materials manually.

## How the queue works

1. Find an uncompleted, unlocked Blacksmith recipe within the selected range. Smart queue prefers immediately craftable, then vendor-supplied, then gatherable work within five levels of the highest eligible recipe.
2. Read ingredient quantities and count available NQ/HQ inventory. Do not count items equipped or in the Armoury Chest.
3. Look up normal NPC GilShop inventory from game sheets and choose a reachable shop within budget. Use the in-game teleport list for attuned zones and vnavmesh for the local route. Verify the target NPC, gil-shop handler, live item ID/price, and shortage before buying.
4. If the item isn't available from a reachable gil shop, ask GBR to gather missing materials in a batch to the necessary inventory totals when supported.
5. If the material is itself craftable, recursively plan a subcraft. Other crafting jobs are enabled by default and ForgePath detects saved job-matching gearsets automatically; optional overrides remain available. It checks actual levels and recipe unlocks. Existing configurations are upgraded to this default once; disable cross-job crafting in Settings if desired.
6. If no supported gil shop, gathering route, or subcraft can supply an item, use the optional Market Board fallback within the configured gil and quantity limits. Re-plan after each purchase, gathering task, or synthesis. Before every new Artisan request, automatically open the intended recipe in the in-game crafting log and wait for the menu to become ready. The menu closes before gathering, shopping, or gearset changes. Confirm first-time recipe completion against the live crafting-log mark; monitor inventory for intermediate and repeat crafts.
7. Skip or pause on unsatisfied prerequisites, insufficient gear, missing unsupported materials, incompatible dependencies, timeouts, combat/duty/cutscene, or inventory issues. A blocked recipe includes its reason.
8. Stop at level 100 unless **Finish crafting log after reaching level 100** is enabled.

First-time crafting by itself does **not guarantee** leveling to 100. When no unfinished recipe is eligible, the optional **Repeat completed recipes only if blocked on XP** setting can synthesize a completed recipe close to the current level until another unlock becomes available. It has a configurable per-session repeat limit and stops on no observed XP gain. Existing recipes may also need to be synthesized as ingredients; those are subcrafts, not new first-time targets.

## Scope and limitations

- Tracks the **normal leveling notebook** (1–100), not every special/master/expert/housing recipe in the game. Some special recipes do not have a regular notebook completion marker.
- The gil-shop index uses game-sheet item, NPC, event and location data and confirms the actual shop and price at purchase time. Some script-only or seasonal shops, private/locked areas, multi-step dialogues, special currency/exchange shops (including gil-priced exchange interfaces), and vendors without known positions may be unsupported. Items requiring exchanges, combat drops, ventures, or specialist/fishing setup may require manual acquisition when the Market Board fallback is unavailable, disabled, or over budget. GBR is used for supported mining/botany items, including crystals if present in the gathering sheet.
- vnavmesh cannot traverse zone-loading screens by itself. The trainer can teleport to attuned normal aetherytes in the selected territory and reserves the fare against the session budget. Optional Lifestream serves Limsa aethernet travel; its charges are separate. Unattuned zones or complex routes are skipped.
- Gearset setup, gathering unlocks, quest progression, recipe books, crafting stats, food and Artisan solver choices need player setup; repair is delegated to Artisan when enabled.
- A purchase reserves budget when the request is sent. No generic confirmation dialogs are automatically accepted; check manually if required. Pause/stop operations are best-effort: an already-submitted purchase or synthesis may still complete.
- No anti-detection functionality or evasive behavior is included.
- Square Enix [prohibits third-party tools](https://na.finalfantasyxiv.com/lodestone/topics/detail/36c4d699763603fadd2e61482b0c5d56cb2e4547); use can lead to account penalties.

## Build locally (Windows)

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), current compatible Dalamud development references, and an installed XIVLauncher environment. The project uses `Dalamud.NET.Sdk/15.0.0`; verify that your live client is using the matching API. [Dalamud installation/version information](https://dalamud.dev/versions/).

From the repository root, in PowerShell 7:

```powershell
./scripts/Build.ps1
```

If your references are elsewhere, use:

```powershell
./scripts/Build.ps1 -DalamudHome "C:\path\to\Dalamud\Hooks\dev"
```

This runs the standalone planner checks, compiles ForgePath, and verifies the generated plugin package contains the actual DLL and manifest before copying `latest.zip` and `ForgePath.json` to `artifacts/`.

The source archive is **not** an installable plugin. For local development, point Dalamud's Dev Plugins setting at the successfully compiled `ForgePath.dll`.

## GitHub / custom Dalamud repository

GitHub repository (source published; installable package becomes available after a successful release):
- GitHub: `https://github.com/mjtaylor31666/ForgePath`
- Custom Dalamud repository URL: `https://raw.githubusercontent.com/mjtaylor31666/ForgePath/main/pluginmaster.json`

The included **Build and optionally release ForgePath** GitHub Actions workflow builds/test-checks every relevant push to main. Once the build succeeds and the plugin is tested, manually run that workflow from the main branch with **publish = true**. It uploads a versioned `latest.zip` release and then commits `pluginmaster.json` with real release URLs and generated API metadata.

Once a binary release exists and the index contains an entry:

1. In FFXIV, enter `/xlsettings`.
2. Select **Experimental** and scroll to Custom Plugin Repositories.
3. Paste the raw `pluginmaster.json` URL, enable it, and save.
4. Open `/xlplugins`, search **ForgePath**, and install.

If the published owner, repository, or default branch differs, change the project `RepoUrl` and the raw index URL accordingly. The release script derives actual release download paths from GitHub Actions. No fake download URL or DLL is provided.

## Code organization

```
ForgePath/
  ForgePath/
    Plugin.cs             Dalamud lifecycle / commands
    Configuration.cs      Persisted user settings
    MainWindow.cs         Navigation rail and five workspaces
    GameData.cs           Real log, recipes, levels, inventory
    Planning.cs           Pure next-action planner
    MaterialPlan.cs       Inventory-aware material reports and exports
    Trainer.cs            Queue and verified progress state machine
    CraftingMenu.cs       Opens and verifies the real recipe notebook
    MenuHandoff.cs        Retry, readiness, and timeout policy
    Integrations.cs       Artisan / vnavmesh / GBR / optional Lifestream bridge
    Vendor.cs             Supplier detection and bounded shop purchase
    ForgePath.csproj      SDK, version and manifest metadata
  Tests/                  Standalone planner verification
  scripts/                Build and index generation
  .github/workflows/      Build and release workflow
  pluginmaster.json       Empty until successful release
```

See [TESTING.md](TESTING.md) for the planned verification sequence.


### v0.3.1 grouped crafting-material shopping

- Enabled by default: build a single shopping list from the current recipe and its
  required subcrafts, using existing inventory and combining duplicate ingredients.
- Prefer a reachable verified gil shop that covers the most missing material types;
  keep it open while buying each required quantity. When several different shops
  are needed, finish the current visit before planning the next one.
- FFXIV submits purchases one item type at a time. ForgePath sequences them in
  the same visit, confirms the expected inventory increase and settled transaction
  before continuing, and checks the live unit price and session gil budget each time.
- A failed item in one shop does not discard the other items on that visit.
  The trainer replans any remaining materials through other gil shops, gathering
  or subcrafting. Shop and travel costs still respect your settings.
- See the shopping progress on the Trainer tab. Settings → Materials can disable
  grouped purchases to restore one-material planning.


### v0.3.2 mounted and flying vendor travel

- Automatically summon Mount Roulette on longer shop approaches (20 yalms by
  default). Use the game's native action availability; walk when mounting is
  unavailable.
- When mounted and the current area permits unlocked flight, request vnavmesh
  flight navigation. Otherwise ride on the ground. A failed flight route gets
  a bounded ground-route fallback.
- Stop navigation at the vendor, land, dismount, and wait for the game conditions
  to settle before interacting. If necessary, attempt one navmesh-confirmed
  descent. Pause with a useful status if landing cannot be confirmed.
- Both options default to enabled. Settings → Materials exposes independent
  mount and flight toggles and the minimum auto-mount distance. This only
  changes ForgePath's own shop trips; GatherBuddy manages its own movement.


### v0.3.3 Market Board fallback

- After normal NPC shop, gathering and eligible subcraft sources have been
  exhausted, use the current world's live Market Board. Previously failed
  intermediate recipes can be sourced elsewhere.
- Travel to a reachable board using existing shop travel and mounting logic.
  Group market targets for the active recipe and keep the board open while
  rechecking live listings after each confirmed purchase.
- Select the cheapest affordable combination of full listings within the
  remaining quantity and configured surplus. Validate the exact live listing,
  item, quantity, tax, unit price, and both available gil budgets. Reserve at least the ordinary 5% buyer fee.
- Default market cap: 10,000 gil per session, 2,000 gil per unit including tax,
  and at most 5 extra units. Market spending is included in the existing
  overall materials/travel budget. Configure or disable in Settings → Materials.
- No cross-world travel or speculative purchase retries. A failed search,
  untradeable item or unaffordable listing returns to the manual-material
  workflow. An uncertain purchase pauses for inspection.
- Live board search, listing and transaction behavior require in-game validation.


### v0.3.4 Market Board interaction and search repair
- Board approaches stop within 2.6 yalms rather than the NPC's 4-yalm range; vnavmesh uses a tighter approach tolerance. Failed interaction causes a closer on-foot approach and up to three spaced opening attempts. The actual board must be ready before acquisition advances.
- The trainer now populates the real Market Board search field, waits for the rendered matches, selects the exact item ID, and waits for the matching live listing window and fresh server response. It closes its previous listing window before the next search.
- Activity shows opening attempts, range and search status. Spending limits and the single-purchase/confirmation guard are unchanged. If the client refuses to open the board, the trainer pauses with a diagnostic instead of silently skipping the material.

### v0.3.5 empty Market Board search fix
- Start the search as soon as the owned Market Board interface and registered native listing proxy are available, regardless of stale native search/wait flags. Populate and submit the real text field in separate game ticks.
- If the exact item row never appears or its listing request receives no response, submit one bounded exact-ID listing request using the already-open board. Require matching fresh server listing IDs and a settled response before buying; do not retry uncertain purchases.
- Activity reports the actual material name and item ID, query strategy, server request status, and listing readiness. The same gil and stack limits apply.

### v0.3.6 Market Board purchase handoff
- Prefer the listing cache owned by the actual Market Board agent. Recognize newly opened, matching rendered results that are stable across game frames, even if the Dalamud offerings event was missed.
- Use the game's listing UI to select a verified row and explicitly confirm the standard purchase dialog; compare the native staged listing ID, seller, item, quantity, price, tax and quality before confirming. Never answer unrelated dialogs or override disabled confirmation buttons.
- Track the outbound purchase request and server acknowledgment. Wait for the inventory increase before continuing; never automatically retry a potentially submitted transaction.
- Activity identifies price/stack/budget limits, rendered row mismatches, pending dialogs and server response status. A rejected listing before selection does not reserve gil. Limits are unchanged. The purchase prompt is recognized in English; an unknown or special/disabled warning requires manual attention.

### v0.3.7 section shopping and current-world price comparison
- Default section mode groups normal Blacksmith notebook recipes into five-level bands (1–5, 6–10, …, 96–100). Starts with the highest eligible range and completes its eligible unfinished recipes before moving on. Completed, locked, skipped and out-of-filter recipes are excluded. A recipe with unavailable manual ingredients is deferred so its materials do not get purchased speculatively.
- Shared-stock planning reserves each owned ingredient only once, expands obtainable subcrafts and prioritizes section intermediates for reuse. Shop visits consolidate the total missing quantities by NPC/shop, recheck live inventory and retain budget, bag and transaction safeguards. When the estimate exceeds the budget, prioritizes the current recipe. Section batching can be disabled.
- Crafting Log includes level sections with completion counts, Preview section materials, and Train this section. The Materials page lists combined inventory targets, deferred recipes, and Artisan/GBR exports. Trainer shows active section progress.
- Compare Universalis uses the public current-world API in asynchronous batches of up to 50 IDs, caches results for five minutes and ignores quotes more than 30 minutes old. It sends only the world ID and public item IDs, not character identifiers. Compares full purchasable stacks, quantity, tax and the one-time market teleport fee against the cheapest known reachable NPC material cost. Conservatively excludes uncertain avoided NPC teleport savings. If multiple discounted items justify a visit, purchases all of them at the board (and market-only requirements if eligible).
- A Universalis quote is advisory; never buys a quoted listing ID. Rechecks exact live market listings, stack and price limits and strict discounted spend caps before purchase; if the price changes, stock disappears, quotes fail, or the total is not cheaper, fall back to NPCs. Market fallback for items not available through vendors, gathering or crafting remains.

### v0.3.8 RetainerReach first

- **Retrieve stored materials first (RetainerReach)** is enabled by default in Settings → Materials. Install RetainerReach from `https://plugins.xivhub.net/pluginmaster.json` and enable its AllaganTools (InventoryTools) dependency. Open/scan each retainer in AllaganTools at least once; keep its cached inventory current. The public inventory IPC is version 1, checked against RetainerReach 0.11.4 source.
- ForgePath plans the current recipe or eligible unfinished five-level section using live bags first, then available NQ/HQ retainer stock, then normal vendor/gather/subcraft/market sources. Shared reservation avoids counting the same stored unit twice. Retainer rows show the desired pull separately from any residual purchase/gather target.
- Close the crafting notebook, approach a visible nearby Summoning Bell with vnavmesh when necessary, then submit a single item-ID/quality batch via RetainerReach's signature-checked public planner and launcher. Its scheduler handles visiting multiple retainers. No remote or cross-zone bell travel is implemented: if no bell is visible/reachable, move beside one and Resume. RetainerReach owns all actual withdrawal operations; its native implementation may withdraw an entire stack despite requesting a smaller amount.
- Confirm live bag quantities after RetainerReach finishes and its UI settles. Rebuild the material plan, compare Universalis vs NPC prices only for remaining vendor shortages, and continue the normal gathering/crafting workflow. No gil is spent on withdrawals. A failed/unconfirmed pull pauses rather than attempting speculative purchases or repeated withdrawals. Unavailable dependencies pause missing-material work; disable retainer priority to use the old sourcing flow.
- RetainerReach reports cached normal item pages, not retainer crystals, market listings, equipped gear or gil. An initialized but empty cache cannot be distinguished from an actually empty retainer; scan all retainers before running if you want accurate savings. Compatibility and real in-game withdrawal/navigation need live testing; the upstream public withdrawal methods are not a stable IPC.
