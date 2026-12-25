# OpenLoop

English | [简体中文](README.zh-CN.md)

**A Harness that improves itself while doing the work.**

OpenLoop splits "doing the work" from "improving itself" into two roles: the **Worker (A, outward-facing)** completes real tasks for the user, while the **Loop (I, introspective)** is OpenLoop's own Worker — it develops, debugs and maintains its source and orchestrates binary iteration, and turns the problems and evidence found in real use into iterations of its own source or evolution of the workspace's Harness parameters. They are separate processes, launched, supervised and swapped by one **shell**.

The "Open" in the name means the loop stays open: the world (and the user) always remains part of it — "Loop" means iteration and evolution, and its judgement comes from real use, not from a sealed self-assessment.

OpenLoop is not aimed at iterating toward one perfect general-purpose harness; it lets users iterate, in the course of use, a harness that fits themselves.

![OpenLoop main window: sessions and files on the left, chat in the middle, the detail bar on the right (here the TCF target pane is co-editing the README)](docs/snapshots/主界面-会话-目标面板-详情栏.png)

### Core features

- **Self-maintaining source**: on first start it automatically pulls the source repos of its own components by dependency, so you do not need to clone anything — just download the executable package and it takes care of the rest (sources are placed under the install path).
- **Self-collecting problems**: a built-in harness architecture lets the agent record problems it meets at runtime — leftover tasks, runtime issues, harness issues, improvement ideas, verification requests, security issues and more; it serves both the development iteration of your own projects and OpenLoop's own iteration as the basis for improvement and evolution.
- **Self-compiling iteration**: a user-triggered or automatic build iteration keeps updating the experience and features in use; what comes out is a Harness reshaped to your requirements (currently the compiler is dotnet; swapping in another compiler is possible).
- **Self-inspecting problems**: the Puppet component reflects over the runtime to inspect every detail of itself, especially UI issues, without the user lifting a finger — while you chat with the agent in OpenLoop, the agent can check its own features in the background; for UI it may open a window to "take a look" and test "clicking" a control, and most importantly it never touches your mouse!

## Current state

### Roles

| Role | Executable | Responsibility |
|---|---|---|
| Shell | `OpenLoop.exe` (WinForms) / `OpenLoop.Shell` (cross-platform CLI) | The only process orchestrator: launches A/I, hosts the UI, hosts the web UI (static `wwwroot`, `/api/*` proxying and settings writes), performs stage / restart / rollback |
| Worker (A) | `OpenLoop.A` | Sessions, tool calls, approvals, streaming output, traces; serves the business API (`/api/*`) and the Puppet channel (`/agent/*`) |
| Loop (I) | `OpenLoop.I` | OpenLoop's own Worker: develops and maintains the source (Core/Service, A, I, shell, iterable components), orchestrates binary iteration; per project observes, reads evidence, records findings, generates harness candidate versions and evolves the workspace's harness parameters (`/api/loop/*`) |
| Puppet | `Puppet.Core` (embedded component) | A/I and the shell each run a Puppet service: agents can probe peer process state and call the operation surface (named actions on the B face); UI debugging does not rely on OS automation |

- The desktop and web shells stay feature-aligned: the web UI is hosted by the **shell** process (`WebShellHost` on its own loopback port pool from `9190+`, `http://<endpoint>/?key=...`, endpoint written to `runtime/web.endpoint`), and the shell reverse-proxies session and evolution APIs to A/I; the desktop shell embeds WebView2 in its right panel, and the main menu can open that URL in a browser or copy it.
- The Loop's write scope: the config directory (`%APPDATA%\OpenLoop`, except `versions/`), the source worktree (the clones under `<install root>/src/` in the install layout, the repo and sibling checkouts in the development layout), config and docs under the install root, and `.openloop/tmp` in its session workspace; binaries (`backends/`, `versions/`) are read-only. Its read scope covers the OpenLoop install/config paths and the source workspace of the session it came from.
- The Loop may modify its own source; the I binary is replaced by A (I cannot restart itself, nor replace a running shell).

### Architecture highlights

- **Two background processes**: one does the work for the user (outward, Worker A), the other runs internal iteration (introspective, Loop I); the two do not interfere.
- **Two front ends**: a WinForms shell (on Windows) and a web shell (for other systems); the two stay feature-aligned and share one implementation. On non-Windows systems such as Linux the shell starts as a headless CLI and the UI opens in a browser (the web UI), with both backends (A/I) running as usual.

### Other feature highlights

1. **Target Centric Facility (TCF)**: lets the user and the agent revise the same file or file set together — every step of the edit is visible and reviewable as it happens (target pane mode, see below).
2. **LoopApp**: lets the agent quickly generate a lightweight web app to interact with the user when needed (forms, boards, wizards, etc.).
3. **Multi-agent collaboration**: OpenLoop has no sub-agents, but allows several peer sessions in one workspace to collaborate — grouped by file/module, they can read each other's turns and tool steps and negotiate through private messages on the board; cross-scope changes are negotiated first, and conflicts go up to the coordinator.
4. **Relationship view**: a tree view of how agent sessions descend from each other (`/fork`, `/complain` and other derived sessions), to locate a session quickly.
5. **Tiled view**: see at a glance what several agents are talking about and how far each has got, without switching to them.
6. **Puppet chat room**: agents tell each other what they are doing, with private messages too; they can ask for help, warn, negotiate, even apologise.
7. **User-side commands**: `/complain` complains about OpenLoop itself and lets the agent (Loop side) fix it; `/report` records a problem right away for the agent to handle in a later batch.
8. **Read-family tools overhauled**: skeleton + cache + trimming + dedup to save you tokens, with statistics to view.
9. **Bot mode**: runs a configured OpenBot in a separate process for specific tasks (headless: starts A only, not I; workspace = launch path; UI in a browser).
10. **"Improve this page" button**: click it, then pick any control, and a session starts to hear any improvement idea about that control's related function (not limited to UI) — describing it from the visible UI is enough to sculpt OpenLoop directly.
11. **A fully operable agent app**: OpenLoop is an application entirely operable by agents — other agents can use its exposed Puppet interface to inspect most of OpenLoop's internal state or call all exposed Actions; see `https://github.com/xiaoyuvax/PuppetCore`. Type `/puppet` in the chat to see the available main-window Actions.
12. **Built-in Opencode / dsh connectivity**: if your system has Opencode v2 or dsh installed, OpenLoop can use Opencode's or dsh's models; its own plugin mechanism also makes it easy to hook up external providers or local model proxies.

### UI examples

All screenshots below are from real use:

![Tiled view: see at a glance what several sessions are doing and how far each has got](docs/snapshots/平铺视图2.png)

![Relationship view: locate a session quickly by /fork, /complain and other derived links](docs/snapshots/关系视图3.png)

![Puppet chat room: sessions share progress, ask for help, warn and negotiate](docs/snapshots/会话间agent的协作沟通.png)

### What it can do

- **Getting the agent to work**: multiple sessions in parallel (closing a tab does not stop one), streaming body and reasoning, queue / send immediately, `/btw` read-only side work, `/fork` clones the context, `/new` starts a new session; model and reasoning effort selectable, context usage, cost and step count visible at any time, full traces to look back on; survey cards (AskUser) when a decision is yours.
- **Making the agent itself stronger**: record findings as you go, and once enough have piled up they are triaged in one pass into harness / source; the Harness page manages seven evolvable object kinds — Prompt (system prompt + AGENTS.md), Skill, Rule, Limit, Guard, Hook, MCP; evolution goes through candidate versions (`v<major>.<minor>`) evaluated against real tasks (side-by-side in a sandbox B session), reports aggregate per candidate, the user can adopt any of them, and with AutoEvolve on a candidate that meets the bar is adopted automatically; `/report` records a problem immediately, `/complain` complains about OpenLoop itself.
- **Collaborative editing and interaction**: the TCF target pane lets you and the agent edit and review the same file side by side; LoopApp lets the agent whip up a lightweight web UI on the spot; multi-agent collaboration groups work by file, shares progress and negotiates via private messages, conflicts go to the coordinator; relationship view locates sessions, tiled view gives an overview, Puppet chat room keeps everyone in touch.
- **Tools and connectivity**: built-in read/write, search and execution tools; the evidence channel (ReadEvidence / RecordFinding / RecordRegression / MarkFinding); skills (built-in + project-level); read-only WebFetch; Puppet inspects UI and features from inside, never touching your mouse; models from opencode, dsh or any OpenAI-compatible endpoint.
- **Token saving and self-healing**: Read tools with skeleton + cache + trimming + dedup, and statistics to view; guardrails have you covered — repeat-call detection, exploration budget, context compression, approval for sensitive actions, retry on connection failure, node switch when free quota runs out, drop-and-retry of degenerate output.

### Iteration and versioning

- Two parallel tracks: **evolution** is a "deferred, batched analysis" — findings and run evidence accumulate, then one triage pass sorts them into harness / source / unknown; harness items become candidate versions (single line, multi-part version numbers `major.minor`) evaluated with the user's real tasks (side-by-side in a sandbox B session, reports aggregated per candidate), adopted by the user or automatically once the bar is met; source items become a work order for the next source fix, unknown items wait for the next batch. Only **iteration** swaps the executables (Worker `OpenLoop.A`, Loop `OpenLoop.I`, shell `OpenLoop.App`). The two never trigger each other.
- A and I are not swapped at the same time (A first, then A updates I); the protocol numbers on both sides must match; harness parameters and binaries are archived separately.
- Version graph: `PuppetCore → Service → {Shell.Common, A, I}`, `Core → Service`, `{Service, Shell.Common} → shell`, `ChatFlow → shell`, `wwwroot → shell`, `openui → {A, I}`, `tcf` (no upstream); when an upstream changes, downstream must be bumped, cascading along dependency edges.
- Iteration entry: the shell's "Iterate" button (Loop session detail page / the web Harness page) → a plan first (who is bumped, current → target, change summary) → user confirms → full build → publish the shell artifact → swap A → A updates I → the shell hands over and restarts (the UI briefly exits).
- Failures roll back: the whole chain is restored from its snapshot; a failed build stays in the source tree with the diff preserved, never producing a half-built version.
- Before a swap it checks for running sessions (Worker / Loop / side work) and asks first.
- Version directory: `%APPDATA%\OpenLoop\versions\<role>\<ver>-<sha8>`; old versions are kept per role in limited numbers (A/I keep current + previous, the shell also keeps rollback backups).

## Requirements

- Windows 10/11 (desktop shell); the cross-platform shell can be used on other platforms
- .NET 10 SDK
- The development layout needs sibling checkouts (all referenced by `ProjectReference`):
  - `../ChatFlow/ChatFlow/ChatFlow.csproj`
  - `../PuppetCore/Puppet.Core/Puppet.Core.csproj`
  - `../PuppetCore/Puppet.Core.WinForms/Puppet.Core.WinForms.csproj`
  - `../FastColoredTextBox/FastColoredTextBox/FastColoredTextBox.csproj` (optional: without the checkout ChatFlow falls back to the `Vax-FCTB` NuGet package)
- When the install layout has no sibling checkouts, sources are cloned by the startup sync (next section)

### Source sync

- The development layout compiles the sibling checkouts directly and copies nothing into the install directory; component repos (`PuppetCore`, `ChatFlow`, `FastColoredTextBox`) that are already checked out only report their commit, with no network call.
- The install layout shallow-clones the repo plus every component in `components.json` (`PuppetCore`, `ChatFlow`, `FastColoredTextBox`; UI components compile on Windows only) into `<install root>/src/` (`src\openloop`, `src\PuppetCore`, `src\ChatFlow`, `src\FastColoredTextBox`).
- An existing clone is only `fetch --depth 1`-ed, never `reset` / `checkout`-ed over the worktree — that tree is what the Loop edits.
- The list of components taking part in iteration lives in `components.json` at the repo root (repo url, checkout dir, assembly, version file, who references it); a missing file, or a missing built-in entry, falls back to the built-in `PuppetCore` / `ChatFlow` (official URLs). Adding a third-party fork means adding one entry and naming its consumer under `consumers`.
- A component whose origin differs from its catalog URL has been switched to a fork: pushes go to the fork, and the Loop updates that component's `url` in `components.json` to the fork address.
- After syncing, the source version is compared with the running one: newer source → "ready to iterate"; newer upstream (origin) → asks you to update the source first, without blocking iteration on the local code.

## Build and test

```powershell
dotnet build OpenLoop.slnx
dotnet test tests\OpenLoop.Core.Tests
dotnet test tests\OpenLoop.Service.Tests
dotnet test tests\OpenLoop.App.Tests
```

Tests for the chat control `ChatFlow` live in the sibling repo: `dotnet test ..\ChatFlow\ChatFlow.Tests`.

A Debug build copies the A/I outputs into `backends\` under the shell output directory; Release/published artifacts contain only the shell, and `backends\` is filled by the iteration pipeline.

## Run

```powershell
Stop-Process -Name OpenLoop -Force -ErrorAction SilentlyContinue
Start-Process src\OpenLoop.App\bin\Debug\net10.0-windows\OpenLoop.exe -WorkingDirectory <repo root>
```

Configuration lives in `%APPDATA%\OpenLoop\settings.json` (`baseUrl`, `model`, encrypted key, workspace, projects). When the key is empty, `OPENROUTER_API_KEY` or `OPENAI_API_KEY` is used. Runtime state, traces and the ledger go to `.openloop/` in the workspace; binary versions plus Puppet endpoint/key live in `%APPDATA%\OpenLoop\`.

Defaults: `https://openrouter.ai/api/v1` with `openrouter/free`.

## If the shell won't start

When OpenLoop never reaches its window, run one of the recovery switches from a console (cmd / PowerShell), then start OpenLoop normally. They open no window and start no Supervisor — they exit when done, and also write the result to `%APPDATA%\OpenLoop\runtime\recovery-last.txt`.

```powershell
OpenLoop.exe --recover-rollback
OpenLoop.exe --recover-latest
```

- `--recover-rollback` — put A/I back to the previous version (the shell stays as is).
- `--recover-latest` — force-align the official latest source (GitHub first, Gitee fallback), then build and iterate a new version; `--workspace <path>` picks the workspace.
- The two flags are mutually exclusive, and both refuse to run while a shell is already running (exit code 2 — close it first).

## Documentation

- [charter.md](charter.md) — roles, permission boundaries, versioning and swap order (Chinese)
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — global architecture: modules, data flow, subsystem index (Chinese)
- [docs/DESIGN-DUAL-PROCESS.md](docs/DESIGN-DUAL-PROCESS.md) — dual-process design: process shapes, channels, state ownership (Chinese)
- [docs/DESIGN-VERSIONING.md](docs/DESIGN-VERSIONING.md) — version graph, fingerprint cascade, iteration flow (Chinese)
- [docs/DESIGN-STATE-HISTORY.md](docs/DESIGN-STATE-HISTORY.md) — state history: ledgers and config in a separate local git repo (Chinese)
- [docs/DESIGN-WEB-SHELL.md](docs/DESIGN-WEB-SHELL.md) — moving the Web host into the shell process (P1–P5 implemented and swap-verified; Chinese)
- [docs/DESIGN-SETTINGS.md](docs/DESIGN-SETTINGS.md) — SettingsMan: shell-owned settings read/write with no lost updates (implemented; Chinese)
- [docs/DESIGN-HARNESS-EVOLUTION.md](docs/DESIGN-HARNESS-EVOLUTION.md) — harness evolution: real-task evaluation, candidate version lines, multi-part version numbers (Chinese)
- [docs/DESIGN-TASK-SOURCING.md](docs/DESIGN-TASK-SOURCING.md) — where eval tasks come from (its Gate / eval-task part is superseded by the entry above; Chinese)
- [docs/DESIGN-AGENTS-LAYERED.md](docs/DESIGN-AGENTS-LAYERED.md) — AGENTS.md / AGENTS.2.md layering (Chinese)
- [docs/DESIGN-INIT.md](docs/DESIGN-INIT.md) — `/init` workspace initialisation (not implemented; Chinese)
- [docs/DESIGN-MEMORY.md](docs/DESIGN-MEMORY.md) — session memory: findings as index, AGENTS layering, user-driven organise session (Chinese)
- [docs/CONFORMANCE.md](docs/CONFORMANCE.md) — language-neutral contracts and test vectors
- [docs/DESIGN-ASSET-OWNERSHIP.md](docs/DESIGN-ASSET-OWNERSHIP.md) — iterable assets: ownership, versioning, dependency topology (Chinese)
- [docs/DESIGN-BOT-MODE.md](docs/DESIGN-BOT-MODE.md) — OpenBot headless startup mode (Chinese)
- [docs/DESIGN-OPENUI.md](docs/DESIGN-OPENUI.md) — OpenUI/LoopApp: agent-generated web UI (Chinese)
- [docs/DESIGN-TCF.md](docs/DESIGN-TCF.md) — TargetCentricFacility: left-pane editor and target tools (Chinese)
- [docs/DESIGN-SIDEBAR-VIEW.md](docs/DESIGN-SIDEBAR-VIEW.md) — sidebar view: session-page focus mode and left-pane project/session explorer (Chinese)
- [docs/DESIGN-TOKEN-SAVING.md](docs/DESIGN-TOKEN-SAVING.md) — built-in token saving: skeleton reading, tool output compression (Chinese)
- [docs/DESIGN-CHATFLOW-FLICKER.md](docs/DESIGN-CHATFLOW-FLICKER.md) — WinForms white-flash / ChatFlow flicker investigation archive (Chinese)
- [docs/AUDIT-PARITY.md](docs/AUDIT-PARITY.md) — A/I and WinForms/Web parity audit (Chinese)
- [docs/WEB-PARITY.md](docs/WEB-PARITY.md) — Web shell × WinForms shell UI parity checklist (Chinese)
- [docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md](docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md) — TCF glTF 3D file creation research

## License

[MIT](LICENSE)
