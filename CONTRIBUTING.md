# Contributing to OptimalWork

Thank you for your interest in contributing to **OptimalWork**! All roadmap planning and task tracking live in [GitHub Issues](https://github.com/ashtacore/OptimalWork/issues) and the [OptimalWork Project Board](https://github.com/users/ashtacore/projects/10).

## Reporting a Bug

Search existing issues before opening a new one. When filing a bug report, please include:

- **RimWorld version and build** (e.g., `1.7.xxxx`) and active DLCs (Royalty, Ideology, Biotech, Anomaly, Odyssey, etc.).
- **Mod version or commit hash** and your **mod load order** (especially Harmony, `OptimalWeapons`, `OptimalPower`, `OptimalHunting`, `FSF Complex Jobs`, `RimHUD`, or other work/AI mods).
- **Colony context**: relevant colonists (skills, passions, work settings, locks), active mode (`Monitor` / `Recommend` / `Auto`), active emergencies or shortages, and relevant OptimalWork settings.
- **Steps to reproduce** on a test colony, what happened, and what you expected to happen.
- **Sanitized logs/screenshots**: remove personal file paths, account names, and private details before uploading.

## Proposing Features or Balance Changes

Open a GitHub issue before starting work on a major feature or policy change. Describe:

1. The colony situation or problem you are trying to solve.
2. How vanilla RimWorld and current OptimalWork rules behave.
3. The proposed behavior, any configuration options or safety defaults needed, and how a player will verify the improvement.

Check current RimWorld 1.7 game definitions when making claims about vanilla work givers, bills, recipes, fuel rates, or job drivers.

## Developing Locally

1. Check the [Project Board](https://github.com/users/ashtacore/projects/10) and pick or open an issue before making substantial changes.
2. Fork the repository, clone your fork, and create a focused branch from `main` linked to the issue.
3. Follow the [Build and Test](README.md#build-and-test) instructions using your own local installation of RimWorld 1.7 and Harmony 3.
4. Keep changes focused and add contract-level regression tests in `Tests/` for any forecasting, priority balancing, task dispatch, or skill/training routing behavior you change.
5. Preserve player orders (`playerForced` jobs), queued commands, drafted state, explicit priority locks, safe designation defaults, and save compatibility.
6. Run the Release build and console test suite. For game-facing changes, verify behavior in a separate test colony with Harmony and, when applicable, `RimHUD` and `FSF Complex Jobs`. Report any combinations you could not test.
7. Open a pull request that references the linked issue, summarizes the change, lists test results, and calls out any known limitations. Include screenshots for UI changes.

## Repository Hygiene & Licensing

- Keep game files, third-party mod files, compiled assemblies (`OptimalWork/Assemblies/`), saves, and logs out of commits.
- Contributions are licensed under the [MIT License](LICENSE). Only submit work you have permission to share.
