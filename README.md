# ForgePath
**Blacksmith crafting-log trainer for FFXIV (levels 1–100)**

ForgePath is a development-stage, independently created Dalamud plugin. It reads your character's normal Blacksmith crafting notebook and plans first-time syntheses using your actual job level, recipe unlocks, crafting-log completion and inventory. It coordinates existing third-party plugins rather than implementing crafting or gathering rotations itself.

**Status:** Development release, v0.1.1.0. The C# source and build pipeline are available; check GitHub Actions for compiler/test results. Live in-game testing is still required. The repository index intentionally starts as an empty array until a real binary release exists.

## In-game interface

Enter `/forgepath` to open the window.

| Tab | Purpose |
|---|---|
| **Trainer** | Blacksmith level and crafting-log progress, dependency checks, current recipe, queue state and gil budget; Start, Pause, Resume, Skip, End Session. |
| **Crafting Log** | Searchable list of unfinished regular level 1–100 Blacksmith recipes, level, unlocked/locked/blocked status, ingredient details, and a button to craft a selected recipe. Completed recipes are hidden automatically. |
| **Settings** | Level range, gearsets, optional XP repeats, spending limits, material sources, optional travel, and supplier position capture. |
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
| [vnavmesh](https://github.com/awgil/ffxiv_navmesh) | Walks to the guild supplier in the current territory. |
| [GatherBuddy Reborn](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn) | Gathers missing supported materials using a temporary gather-only list. |
| [Lifestream](https://github.com/NightmareXIV/Lifestream) — optional | If enabled in Settings, handles teleport to Limsa and the Aftcastle aethernet connection. Otherwise, ForgePath pauses for cross-zone travel. |

GBR's gather-only bridge is **version dependent** rather than a guaranteed public IPC. ForgePath checks the signatures of the bridge it knows and reports an incompatible version instead of guessing endpoints. Gearsets and the normal gathering jobs/areas must already be unlocked and configured.

## Setup

1. Unlock Blacksmith at the Blacksmiths' Guild and create a Blacksmith gearset. Note the number shown in the in-game Gear Set List.
2. Install and enable Artisan, vnavmesh and GatherBuddy Reborn; configure their settings and make sure they work individually.
3. Load ForgePath. Start Trainer will open the crafting log automatically if its recipe-unlock data is not initialized.
4. In ForgePath → Settings, enter the Blacksmith gearset number and choose your vendor gil budget and per-item price limit.
5. Begin close to **Smydhaemr**, the Blacksmiths' Guild supplier in **Limsa Lominsa Upper Decks**, roughly **X:10.6, Y:15.1** (nearest aethernet shard: **The Aftcastle**). Use **Capture Nearby Supplier** if its position isn't found in the game's location data, or to persist a verified world-space position.
6. Open the Crafting Log tab and confirm it contains your real unfinished recipes. Start with one easy recipe using **Craft This Recipe**, then test the automatic trainer.
7. Keep a valid Artisan solver, sufficiently good crafting gear, inventory space, and suitable gathering gear. You can pause to adjust equipment or supply missing materials manually.

## How the queue works

1. Find an uncompleted, unlocked Blacksmith recipe within the selected range, prioritizing the closest level to your current Blacksmith level.
2. Read ingredient quantities and count available NQ/HQ inventory. Do not count items equipped or in the Armoury Chest.
3. Prefer the guild supplier for items known to be sold there. Move to the supplier with vnavmesh, then verify the live shop and price before submitting the exact item ID and shortage only. Never buy from the Market Board.
4. If the item isn't available from the guild supplier, ask GBR to gather it to the necessary inventory total when supported.
5. If the material is itself craftable, recursively plan a subcraft. By default, only Blacksmith subcrafts are allowed. Optional other-crafter support uses explicitly configured gearsets and checks their actual levels and recipe unlocks.
6. Re-plan after each purchase, gathering task, or synthesis. Before every new Artisan request, automatically open the intended recipe in the in-game crafting log and wait for the menu to become ready. The menu closes before gathering, shopping, or gearset changes. Confirm first-time recipe completion against the live crafting-log mark; monitor inventory for intermediate and repeat crafts.
7. Skip or pause on unsatisfied prerequisites, insufficient gear, missing unsupported materials, incompatible dependencies, timeouts, combat/duty/cutscene, or inventory issues. A blocked recipe includes its reason.
8. Stop at level 100 unless **Finish crafting log after reaching level 100** is enabled.

First-time crafting by itself does **not guarantee** leveling to 100. When no unfinished recipe is eligible, the optional **Repeat completed recipes only if blocked on XP** setting can synthesize a completed recipe close to the current level until another unlock becomes available. It has a configurable per-session repeat limit and stops on no observed XP gain. Existing recipes may also need to be synthesized as ingredients; those are subcrafts, not new first-time targets.

## Scope and limitations

- Tracks the **normal leveling notebook** (1–100), not every special/master/expert/housing recipe in the game. Some special recipes do not have a regular notebook completion marker.
- The guild supplier stock is based on documented wares and confirmed against the live shop. Items requiring exchanges, Market Board purchases, combat drops, ventures, or specialist/fishing setup may require manual acquisition. GBR is used for supported mining/botany items, including crystals if present in the gathering sheet.
- vnavmesh cannot traverse zone-loading screens by itself. Use optional Lifestream or travel manually to the Aftcastle. Lifestream requires attunement and may spend teleport gil separately from ForgePath's vendor budget.
- Gearset setup, gathering unlocks, quest progression, recipe books, crafting stats, food, Artisan solver choices and repairs are not automated automatically by ForgePath.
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
    MainWindow.cs         Four-tab ImGui interface
    GameData.cs           Real log, recipes, levels, inventory
    Planning.cs           Pure material/dependency planner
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
