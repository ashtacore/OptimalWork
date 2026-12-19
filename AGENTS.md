# Development Rules

## Default Context

This repository contains **OptimalWork**, a RimWorld 1.7 mod (`net10.0`, Harmony 3) that provides colony-aware work priority management, fine-grained task dispatch, emergency overrides, and skill-aware assignment & training. It is a clean-slate successor to `PutInTheWork` and a full replacement for `AdaptivePriorities`.

### Repository Structure

| Path | Description |
| --- | --- |
| `OptimalWork/` | RimWorld 1.7 mod output (`About/About.xml`, `Defs/`, `Patches/`, build output in `Assemblies/` — gitignored) |
| `Source/` | C# mod project (`OptimalWork.csproj`), split into pure domain logic (`Core/`) and thin RimWorld/Harmony integration (`RimWorld/`) |
| `Tests/` | Standalone `net10.0` console test runner (`OptimalWork.Tests.csproj`) that links pure logic files from `Source/Core/` |
| `README.md` | User-facing overview, capabilities, automation modes, and build/test instructions |
| `CONTRIBUTING.md` | Contribution, issue, and PR guidelines |

**No `MOD-PLAN.md` in repo:** Roadmap planning, milestone breakdowns, and task tracking live exclusively in [GitHub Issues](https://github.com/ashtacore/OptimalWork/issues) and the [OptimalWork GitHub Project](https://github.com/users/ashtacore/projects/10), with high-level user-facing documentation in `README.md`.

## GitHub & Project Workflow

All non-trivial work is driven by GitHub Issues tracked on the **OptimalWork** GitHub Project (`https://github.com/users/ashtacore/projects/10`):

- **Plan in Issues, not repo plan files:** Divide work into focused GitHub Issues linked to the OptimalWork Project board before implementing features.
- **Branch & PR discipline:** Create focused branches from `main` linked to the target issue (`gh issue develop <issue> --name <branch>`). Keep each PR scoped to its issue.
- **Project status:** Move issues across the project board (`Todo` → `In Progress` → `Done`) as work progresses and merges.
- **External actions & confirmations:**
  - Before posting a public comment or opening an issue on a third-party/upstream repo, confirm target and text first.
  - On this repository (`ashtacore/OptimalWork`), follow `CONTRIBUTING.md`: every PR must reference its linked issue, summarize the change, report build/test verification, and note any untested RimWorld/mod combinations.
  - Never merge PRs to `main`, delete remote branches, or force-push shared history without explicit maintainer approval.

## Architecture & RimWorld Mod Rules

### Keep Domain Logic Pure and Testable

- **Strict separation of concerns:** Colony-state forecasting (bleeding slack, fuel/power burn rates, food/crop nutrition runways, perishable loss scoring), baseline priority balancing, specialist-vs-apprentice matching, claim coordination, and hysteresis MUST live in pure C# classes under `Source/Core/` with **zero dependency on `Verse`, `RimWorld`, or `UnityEngine`**.
- **Thin RimWorld adapter layer:** `MapComponent` observation, `JobGiver_Work` / `WorkGiver` dispatch hooks, Harmony 3 patches, vanilla Work tab overlays/controls, `Alert`s, `ModSettings` UI, and save-state (`Scribe_*`) live in `Source/RimWorld/`, mapping RimWorld objects into pure snapshots and applying planned actions back to the game.
- **Data-driven rules, never hardcoded Def tables:** Read live `WorkTypeDef`, `WorkGiverDef.workType`, `CompRefuelable`, `CompQuality`, `RecipeDef`, `Bill`, and `PowerNet` data from RimWorld at runtime. **NEVER hardcode vanilla or modded `WorkTypeDef`, `ThingDef`, or `RecipeDef` tables** for scoring, fuel rates, or quality detection.

### Confirmed Product Invariants

- **Automation modes from day one:** Support `Monitor` (observe only), `Recommend` (propose specific actions/priority changes for approval), and `Auto` (execute within permissions), plus per-category overrides.
- **Never override explicit player intent:** Never interrupt or replace `job.playerForced` jobs, queued player orders, drafted pawns, mental states, or active critical medical treatment/surgery. Respect per-pawn/per-cell locks on baseline priorities.
- **Proactive colony-state management, not idle-decay:** Never demote a work type merely because a pawn has not performed it recently (e.g., Growing before harvest). Baseline priority suggestions and adjustments must be driven by pawn skills, passions, traits, health, live colony backlog/forecasts, and coverage invariants with hysteresis.
- **Safe defaults for designations and bills:** By default, act only on player-marked trees, animals, bills, and designations, and raise actionable RimWorld `Alert`s when a critical supply chain is blocked by missing player permissions. Auto-designating trees, hunts, or prisoner training operations MUST be explicit opt-in settings (default off).
- **Vanilla Work tab augmentation:** Enhance the vanilla Work tab in-place (skill level + passion indicators per work slot, lock/mode/review controls) without rebuilding the entire Work menu from scratch.
- **Bounded, safe emergency interrupts:** Only interrupt *resumable* low-priority jobs (e.g., mining, research, cleaning, art, non-perishable hauling) for verified life-or-death or critical-service deadlines, with cooldowns and critical-need protection.
- **Clean mod & `Optimal*` suite coexistence:**
  - **OptimalWeapons:** Never disrupt or fight weapon-swap jobs.
  - **OptimalPower:** Respect managed generator flick state and read live `PowerNet` state rather than fighting over generator switching.
  - **OptimalHunting:** Coordinate with `OptimalHunting` rather than overriding its hunting-party execution.
  - **FSF Complex Jobs:** Resolve `WorkGiverDef.workType` dynamically after XML patches load.
  - **RimHUD:** Keep custom UI in independent tabs/panels without mutating the pawn inspect pane.

## Code Quality & Central Utilities

- Target **`net10.0`** with `<Nullable>enable</Nullable>` and clean compiler warnings.
- **Fail-safe Harmony 3 initialization:** Wrap Harmony setup in a `[MethodImpl(MethodImplOptions.NoInlining)]` helper called from `[StaticConstructorOnStartup]` inside `try/catch`, verifying Harmony major version 3 so observation/UI degrade cleanly if a patch fails.
- **Search before writing helpers:** Reuse existing domain calculators, snapshot mappers, and guard utilities rather than duplicating eligibility, reachability, or fuel/nutrition calculations across `MapComponent`, dispatch hooks, and UI.
- **TPS & allocation hygiene:** RimWorld runs on a single main thread at 60+ TPS. Avoid per-tick LINQ allocations, per-pawn full-map scans, or repeated `StatExtension.GetStatValue` calls in hot loops. Throttle evaluations (e.g., 120 ticks for urgent triage, 600 ticks for slow forecasts) and invalidate caches cleanly on relevant events.
- **Persistence:** Persist only durable player settings, locks, modes, and per-prisoner training opt-ins in `ExposeData()`. Rebuild transient forecasts, claims, and recommendations cleanly on load.
- **Logging:** Do not spam `Log.Message` on normal ticks. Gate diagnostic output behind a debug-logging mod setting; reserve `Log.Warning` / `Log.Error` for real failures or invalid state.
- **No swallowed failures:** Do not add empty `catch` blocks that hide Harmony patch errors, null `Def` mismatches, or save/load (`ExposeData`) bugs.

## Commands

- **Build mod (Release):**
  ```powershell
  dotnet build Source/OptimalWork.csproj -c Release
  ```
- **Run unit tests (Release):**
  ```powershell
  dotnet run --project Tests/OptimalWork.Tests.csproj -c Release
  ```
- Override local game/Harmony locations when needed:
  ```powershell
  dotnet build Source/OptimalWork.csproj -c Release -p:RimWorldDir="C:/Path/To/RimWorld" -p:HarmonyDir="C:/Path/To/Harmony/1.7/Assemblies"
  ```
- **Never commit** `OptimalWork/Assemblies/`, `bin/`, `obj/`, RimWorld DLLs, saves (`*.rws`), or logs (`*.log`).
- Never commit unless explicitly asked or working within an authorized implementation batch.

## Testing Guidance

Test the contract the system exposes — not internal wiring.

- Every test in `Tests/` must defend one **concrete, externally observable contract**: bleeding slack ordering, multi-doctor assignment, rescue→tend handoff, fuel/power burn-rate and critical-load escalation, nutrition/crop-maturity runway, perishable exposure scoring, specialist-vs-apprentice routing, scarce-organ override, baseline priority hysteresis, or claim expiry/fallback. If you cannot name the failure mode a test catches, do not add it.

### Good vs. Bad Test Filter

- **Good — triage & coordination:** A nearby backup doctor is assigned to a critically bleeding colonist when the distant specialist cannot arrive before fatal blood loss; two doctors are never claimed onto the same patient.
- **Good — supply-chain & blockers:** Hospital generator fuel < 24h elevates only the tree cut + refuel needed for that circuit, not unrelated hauling; when zero trees are marked, a blocker alert is emitted without fabricating unauthorized designations.
- **Good — skill & training routing:** Quality-bearing furniture and scarce organ harvests route to the best specialist, while low-stakes walls or opted-in prisoner training route to a passionate apprentice up to the backup skill target.
- **Good — baseline stability:** Approaching harvest keeps Growing coverage active instead of demoting idle growers; hysteresis blocks marginal priority thrashing.
- **Bad — static echo / tautology:** Never assert that a constructor copied a property, that a list is merely non-empty, or that a default literal equals itself without testing downstream planning behavior.
- **Bad — source-grepping:** Never write tests that read `.cs` files as text and assert on code strings or comments. Test runtime behavior and observable outputs instead.
- **Isolation:** Tests must be deterministic and order-independent with no shared mutable static state leaking between test cases.

## Changelog & Releases

Once releases begin, maintain `CHANGELOG.md` under `## [Unreleased]` with brief, one-line, user-facing entries grouped under `### Added`, `### Changed`, `### Fixed`, and `### Removed`:

- Link internal issue fixes: `Fixed claim leak when a doctor is drafted mid-walk ([#12](https://github.com/ashtacore/OptimalWork/issues/12))`.
- Link external PRs with contributor credit: `Added configurable backup skill targets per work type ([#34](https://github.com/ashtacore/OptimalWork/pull/34) by [@username](https://github.com/username))`.
- Never rewrite already-released sections.
