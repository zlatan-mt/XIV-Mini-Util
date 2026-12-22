# AGENTS.md — XIV Mini Util

Dalamud plugin `XIV Mini Util` for FFXIV. A personal plugin: do not assume public release at scale, operations or an SLA. Do not use the old spec-driven tool workflow.

## 1. Project boundary

- Target: Dalamud API 15 / .NET 10, `Dalamud.NET.Sdk/15.0.0`. Stable and Testing both use `DalamudApiLevel=15`.
- Main project: `projects/XIV-Mini-Util/XivMiniUtil.csproj` (entry `Plugin.cs`, settings `Configuration.cs`, UI `Windows/`, features `Services/`, models `Models/`).
- Features under `Services/`: `Materia` (extraction), `Desynth`, `Shop` (NPC vendor search), `Market` (Universalis prices), `Checklist` (daily and weekly tasks), `Submarine`, `Notification` (Discord and duty-pop alerts).

## 2. Source of truth

1. Code, tests, Git history and the actual state on GitHub
2. This `AGENTS.md`
3. `docs/` (design, release and task notes; read only what the task needs)

## 3. Repository identity guard

- The only canonical repository is `zlatan-mt/XIV-Mini-Util` (`https://github.com/zlatan-mt/XIV-Mini-Util.git`). Never use another repository's history, branches, PRs or checkouts as a base or reference.
- Before implementing, investigating or checking GitHub, run the commands below. Do not start if `origin` or `nameWithOwner` differs from the canonical name, or the main SHA cannot be read.

  ```bash
  git remote get-url origin
  gh repo view --json nameWithOwner
  git rev-parse origin/main
  ```

## 4. Required routing

- **Any code change**: follow the existing C# / Dalamud / ImGui patterns (`GameUiService` + `AddonStateTracker`, `ShopDataCache.InitializeAsync()`, `OnSearchCompleted`).
- **Build or release**: use the commands in §6. If the change affects distribution, check `pluginmaster.json`, `CHANGELOG.md` and `docs/release/custom-plugin-distribution.md`.
- **Title Background / Character Select**: read §8, the guide and the skill it names before editing, before writing a delegate brief for it, and before reading an in-game report. Other tasks do not need it.
- **Review**: the shared policy applies. §7 lists the XIV-specific must-fix items.

## 5. Core invariants

- Do not revert the user's uncommitted changes.
- For changes that touch game UI, automated actions, teleport or notifications, state the side effects and verify them.
- Keep asynchronous initialization and event notification on the existing flow (`InitializeAsync()`, `OnSearchCompleted`).
- When adding a setting, keep `Configuration.cs`, its UI tab and the services that use it consistent.
- No unneeded abstraction, unrelated refactoring or new dependency. Comment only where the code does not show the intent.
- When a change will need an in-game check, build the diagnostic path with it: one action or one pass through the flow collects everything, and the summary report is saved to a file and copied to the clipboard. Do not ask the user for many visual checks, manual searches for diagnostic keys, or repeated setting changes and log captures.

## 6. Validation entry points

```bash
dotnet build projects/XIV-Mini-Util/XivMiniUtil.csproj              # basic
dotnet build projects/XIV-Mini-Util/XivMiniUtil.csproj -c Release   # when release output is affected
dotnet run --project tools/CharaSelectLogicTests                    # Title Background / Character Select logic
bash scripts/release-build.sh                                       # WSL/Linux helper
```

- To verify the Release package on Windows: `powershell -ExecutionPolicy Bypass -File scripts/release-build.ps1`.
- Debug builds are written to devPlugins as `XivMiniUtil.Dev`.
- WSL/Linux lacks some Dalamud DLLs, so warnings are suppressed there. Logic tests and builds do not prove in-game behavior; always state what was not checked in game.

## 7. Safety / prohibited actions (XIV-specific must-fix items)

- Broken distribution files (`pluginmaster.json`, the manifest inside the Release zip, added dependency DLLs) are must-fix.
- Unintended side effects of game UI automation, teleport or notifications, and damage to user data (settings, saved views, presets), are must-fix.
- Never display, save or commit credentials or tokens.

## 8. Title Background UI・実機確認の恒久契約

Applies to `Services/TitleBackground/`, `Services/CharaSelect/`, `Windows/Components/SettingsTab.TitleBackground.cs` and `.CharaSelect.cs`, `Configuration.TitleBackground.cs` and `.CharaSelect.cs`, and `tools/CharaSelectLogicTests/`.

- Read `docs/agent-guides/title-background.md` and the `/title-background` skill first. Where they disagree, the skill wins; both take priority over the in-game check rule in §5. The skill is not in this repository: if the machine does not have it, follow the guide and say the skill was not read.
- The feature is frozen (maintenance only). Investigate or edit it only for the minimum repair of a build break, crash or critical defect, or when the user explicitly asks.
- Never loosen the safety gates, run-scoped decisions, pre-login snapshot, non-persistent probes or `PersistentApplyEnabled`, and never feed world coordinates into FixOn or the camera focus. The guide records the only approved exception.
- The normal screen shows at most a tenth of the old Developer view, with at most 4 controls and 6 status lines. Hiding items (collapsed sections, tree nodes, view switches, closed tabs) does not count as reducing them.

## 9. Replies

- Report briefly in this order: what changed, how it was checked, what remains.
- Show file, command and setting names exactly. Summarize long logs instead of pasting them.
