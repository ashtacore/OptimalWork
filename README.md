# OptimalWork

**OptimalWork** is a RimWorld 1.7 mod (`.NET 10`, Harmony 3) that provides colony-aware work priority management, fine-grained task dispatch, emergency overrides, and skill-aware assignment & training.

## Overview

Vanilla RimWorld's 1–4 Work tab is coarse, and reactive priority mods learn too late (after a crisis has already forced manual clicks) or demote periodic work like Growing right before harvest. **OptimalWork** models live colony state to make proactive, targeted decisions:

- **Colony-Aware Baseline Work Priorities:** Recommends and manages baseline Work tab priorities based on pawn skills, passions, traits, health, live backlog, and coverage invariants—with skill level and passion indicators drawn directly on the vanilla Work tab.
- **Fine-Grained Task Dispatch & Emergency Overrides:** Acts below the WorkType level to coordinate bleeding triage (by time-to-death slack), rescue→tend handoffs, hospital fuel/lighting supply chains, food/fuel shortage recovery, post-battle perishable hauling, and environmental crises (blight, cold snap, freezer outage).
- **Skill-Aware Assignment & Colony-Wide Training:** Routes high-stakes work (quality-bearing furniture/gear, critical colonist surgery, scarce organ harvests) to specialists while routing low-stakes XP-bearing work (basic walls, cheap crafting, minor tending, opted-in prisoner medical training) to passionate apprentices up to configurable backup skill goals.
- **Safe Defaults & Progressive Automation:** Supports **Monitor**, **Recommend**, and **Auto** modes (plus per-category overrides). By default, acts only on player-marked trees, animals, and bills—raising actionable RimWorld alerts when blocked—with optional opt-in settings for auto-designations and training operations.

## Compatibility

Food and Recovery uses ordinary work selection to cut blight, harvest sown outdoor crops during cold snaps or toxic fallout, and move spoiling food to reachable cold storage. Backup cold storage should have at least the source stockpile's priority so vanilla hauling keeps the food there.

On RimWorld 1.7, `Building_WorkTable.CurrentlyUsableForBills()` and `UsableForBillsAfterFueling()` check live power. OptimalWork also checks the live Solar Flare condition before assigning power-dependent food bills or counting them toward baseline work demand. Tables that can operate without power remain eligible under their normal bill rules.

Designed for clean coexistence with:
- [OptimalWeapons](https://github.com/ashtacore/OptimalWeapons), [OptimalPower](https://github.com/ashtacore/OptimalPower), and [OptimalHunting](https://github.com/ashtacore/OptimalHunting)
- [FSF Complex Jobs](https://github.com/FrozenSnowFox/FSF_Complex_Jobs) (dynamically reads live `WorkGiverDef.workType`)
- [RimHUD](https://github.com/Jaxe-Dev/RimHUD) (keeps UI in independent tabs/panels without mutating the inspect pane)

> **Note:** OptimalWork is a clean-slate successor to `PutInTheWork` and a full replacement for `AdaptivePriorities`; do not run it alongside `AdaptivePriorities` or `PutInTheWork`.

## Roadmap & Task Tracking

All roadmap milestones and tasks live in [GitHub Issues](https://github.com/ashtacore/OptimalWork/issues) and the [OptimalWork Project Board](https://github.com/users/ashtacore/projects/10).

## Build and Test

> Requires the .NET 10 SDK (`net10.0`) and a local installation of RimWorld 1.7 with Harmony 3.

```powershell
# Build the mod (Release)
dotnet build Source/OptimalWork.csproj -c Release

# Run the pure-logic unit tests (Release)
dotnet run --project Tests/OptimalWork.Tests.csproj -c Release
```

Override local RimWorld or Harmony paths when needed:

```powershell
dotnet build Source/OptimalWork.csproj -c Release -p:RimWorldDir="C:/Path/To/RimWorld" -p:HarmonyDir="C:/Path/To/Harmony/1.7/Assemblies"
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for bug reports, feature proposals, and local development guidelines.

## License

Licensed under the [MIT License](LICENSE).
