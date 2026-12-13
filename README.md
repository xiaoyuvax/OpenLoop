# OpenLoop

English | [简体中文](README.zh-CN.md)

**A self-iterating open agent.**

OpenLoop splits "doing the work" from "improving itself" into two roles: the **Worker (A, foreground)** completes real tasks for the user, while the **Loop (I, background)** is OpenLoop's own Worker — it develops, debugs and maintains the source and orchestrates binary iteration, and turns real-usage evidence into evolution of the workspace's harness parameters. They are separate processes, launched, supervised and swapped by one **shell**.

The "Open" in the name means the loop never closes: the world (and the user) always stays part of it. The Loop's judgement comes from real use, not from a sealed self-assessment.

## What it is today

### Roles

| Role | Executable | Responsibility |
|---|---|---|
| Shell | `OpenLoop.exe` (WinForms) / `OpenLoop.Shell` (cross-platform CLI) | The only process orchestrator: launches A/I, hosts the UI, performs stage / restart / rollback |
| Worker (A) | `OpenLoop.A` | Sessions, tool calls, approvals, streaming output, traces; also serves the web UI and `/api/*` |
| Loop (I) | `OpenLoop.I` | OpenLoop's own Worker: develops and maintains the source (Core/Service, A, I, shell, iterable components), orchestrates binary iteration, and per project observes, reads evidence, records findings, drafts eval tasks and evolves the workspace's harness parameters (`/api/loop/*`) |

- The desktop and web shells stay feature-aligned. The web UI is served by A on its bus port (`http://<bus>/?key=...`); the desktop shell embeds WebView2 in its side panel.
- The Loop's write scope: the config directory (`%APPDATA%\OpenLoop`, except `versions/`), the source worktree (the `<install root>/src/` clones in the install layout, the repo and its sibling checkouts in the development layout), config and docs under the install root, and `.openloop/tmp` in its session workspace. Binaries (`backends/`, `versions/`) are read-only. Its read scope covers the OpenLoop install/config paths and its session's source workspace.
- The Loop may modify its own source; the I binary is replaced by A (I cannot restart itself or replace a running shell).

### Capabilities

- **Worker**: multiple sessions (closing a tab does not stop it), streaming body and reasoning, pending queue with "send now", `/btw` read-only side work, `/fork` to clone context, `/new` sessions, model and reasoning-effort selection, context usage, cost and step count, full traces, and surveys (AskUser).
- **Tools**: built-ins such as `ReadFile`, `WriteFile`, `ListDir`, `Grep`, `Shell`; `ReadEvidence`, `RecordFinding`, `ProposeTask` for the evidence channel; skills (built-in and project-level); read-only `WebFetch`; Puppet for probing the peer process and its UI.
- **Loop**: OpenLoop's own Worker — reads and writes the source, runs builds and tests, produces and executes iteration plans; one Loop session per project, reading the ledger, traces and findings, turning conclusions into findings or eval-task drafts, and evolving the workspace's harness parameters.
- **findings**: only record an observation that is **not yet handled** and **can be dispatched to exactly one of Prompt / Skill / Rule / Limit / Guard / source**. A problem fixed on the spot goes into the reply or the commit instead; so do time-sensitive progress leftovers ("tests not run", "visual check not done", "binary not replaced until the next iteration") — the next build or iteration invalidates them, so they only become junk in the journal. The Loop and the Worker each record with `RecordFinding` (the Worker only records its own workspace's project problems; OpenLoop's own problems go through `/complain`); the user records with `/report [workspace|host] [harness|prompt|skill|rule|limit|guard|code] <observation>` — the first word may name a workspace (folder name, parent-prefixed when ambiguous) or `host` for the OpenLoop workspace, and the default is the current workspace. `/report` only appends to the journal — it starts no session and triggers no evolution. Handling status is appended to `loop/triage.jsonl`.
- **Harness page**: both Worker and Loop sessions have it in the side panel; it manages the workspace's five evolvable object kinds — **Prompt** (system-prompt template + `AGENTS.md`), **Skill**, **Rule**, **Limit**, **Guard** (Limit/Guard carry the self-healing parameters: connect retry, free-quota recovery, degenerate output). Eval tasks and reports open from the same page, which also triggers evolution/rollback and iteration.
- **Target-centric session**: `/sysprompt` and `/agentsmd` bind the session to a single edit target. The left pane shows the text read-only (it can undock into its own window); the user tells the model what to change in chat and the model writes it, so the pane refreshes as the file changes. The user never edits the text directly. New target types only need a new Kind plus a presentation control; the session flow is unchanged.
- **Models and external agents**:
  - **opencode**: the local OpenCode v2 service is discovered automatically via `~/.local/state/opencode/service.json` and shows up as an OpenCode provider once ready. Model ids look like `opencode/<model>@<provider>`, usable directly as the session model. Free models are marked.
  - **dsh**: with dsh installed it appears as a provider, model ids look like `dsh/<provider>/<model>` — you want it for its plugin ecosystem (e.g. `our-free-model`'s free models) or dsh-only tools. The model list is probed in the background, so reopen the dropdown a beat later.
  - **Anything else**: any OpenAI-compatible endpoint (`baseUrl` + `model`, OpenRouter by default).
- **Guardrails**: repeat-call detection, exploration budget, argument repair, malformed-call retry, context compression, approval for sensitive actions. Connection failures retry until they get through, exhausted free quota swaps the network node, and degenerate output is dropped and retried — all of these self-healing switches and thresholds live in the workspace ledger and can evolve.
- **Puppet**: A, I and the shell each expose a Puppet service, so agents can probe state and call the operation surface (named actions on the B face). UI debugging does not rely on OS-level automation.

### Iteration and versioning

- Two parallel tracks: **evolution** is a *deferred, batched analysis* — findings and run evidence accumulate, then one triage pass sorts them into harness / source / unknown. Harness items become activation-set candidates judged by the Gate; source items become a work order for the next source fix; unknown items wait for the next batch. **Iteration** swaps executables (Worker `OpenLoop.A`, Loop `OpenLoop.I`, shell `OpenLoop.App`). The two tracks never trigger each other.
- One role per iteration, with matching protocol numbers; harness parameters and binaries are archived separately.
- Version graph: `PuppetCore → Service → {A, I, shell}`, `ChatFlow → shell`, `Core → Service`. When an upstream changes, downstream must be bumped, cascading along dependency edges.
- Entry point: the shell's **Iterate** button (Loop session detail page / the web Harness page) → a plan first (who is bumped, current → target, change summary) → user confirms → build → swap A → A updates I → finally publish the new shell and let it restart itself (the UI briefly exits).
- Failures roll back: the whole chain is restored from its snapshot; a failed build stays in the source tree with the diff preserved, never producing a half-built version.
- Before swapping the shell it checks for running sessions (Worker / Loop / side work) and asks first.
- Version directories: `%APPDATA%\OpenLoop\versions\<role>\<ver>-<sha8>`; each role keeps a limited number of old versions (A/I keep current + previous, the shell also keeps rollback backups).

## Repository layout

```
OpenLoop.slnx
├── src/OpenLoop.Core/            agent loop, tools, guardrails, ledger, skills, traces (no UI)
├── src/OpenLoop.Service/         everything around orchestration: worker host, Loop, Web/API, versions, storage
├── src/OpenLoop.App/             Windows shell (WinForms)
├── src/OpenLoop.Shell/           cross-platform shell (CLI)
├── src/OpenLoop.Shell.Common/    shell-side logic shared by both shells (Supervisor etc.)
├── src/OpenLoop.A/               Worker executable
├── src/OpenLoop.I/               Loop executable
├── src/OpenLoop.Assets/          iterable assets, each a separate project with its own version:
│   ├── wwwroot/                  web shell UI (served by A/I on their bus port)
│   ├── openui/                   OpenUI/LoopApp framework (skill + runtime)
│   └── tcf/                      TargetCentricFacility (left-pane editor + target tools)
├── tests/OpenLoop.Core.Tests/
├── tests/OpenLoop.Service.Tests/
├── tests/OpenLoop.App.Tests/
├── docs/                         implementation, dual-process, versioning, task sourcing
└── CHARTER.md                    specification (invariants, permissions, swap order)
```

Compile-time dependencies (also see docs/DESIGN-ASSET-OWNERSHIP.md and docs/DESIGN-VERSIONING.md):

```
PuppetCore ──▶ Service ──▶ { A, I, App/Shell }
Core       ──▶ Service
Shell.Common ──▶ Service
ChatFlow   ──▶ App（desktop shell chat control）
FCTB       ──▶ ChatFlow（源码检出时走 project 引用，否则回退 NuGet 包 Vax-FCTB）
wwwroot / openui / tcf ──▶ Core（可迭代资产库：wwwroot/openui 的 upstream 含 A/I，tcf 无上游）
```

## Requirements

- Windows 10/11 (desktop shell); the cross-platform shell can run elsewhere
- .NET 10 SDK
- The development layout needs sibling checkouts (all referenced by `ProjectReference`):
  - `../ChatFlow/ChatFlow/ChatFlow.csproj`
  - `../PuppetCore/Puppet.Core/Puppet.Core.csproj`
  - `../PuppetCore/Puppet.Core.WinForms/Puppet.Core.WinForms.csproj`
  - `../FastColoredTextBox/FastColoredTextBox/FastColoredTextBox.csproj` (optional: ChatFlow falls back to the `Vax-FCTB` NuGet package)
- The install layout has no siblings; sources are cloned by the startup sync (next section)

### Source sync

- The development layout compiles the sibling checkouts directly and copies nothing into the install directory; component repos (`PuppetCore`, `ChatFlow`, `FastColoredTextBox`) that are already checked out only report their commit, with no network call.
- The install layout shallow-clones the repo plus every component in `components.json` (`PuppetCore`, `ChatFlow`, `FastColoredTextBox`; the UI components compile on Windows only) into `<install root>/src/` (`src\openloop`, `src\PuppetCore`, `src\ChatFlow`, `src\FastColoredTextBox`).
- An existing clone is only `fetch --depth 1`-ed, never `reset` / `checkout`-ed over the worktree — that tree is what the Loop edits.
- The components that take part in iteration live in `components.json` at the repo root (url, checkout dir, assembly, version file, who references it); a missing file, or a missing built-in entry, falls back to the built-in `PuppetCore` / `ChatFlow` defaults (official URLs). Adding a third-party fork means adding one entry and naming its consumer.
- A component whose origin differs from its catalog URL has been switched to a fork: pushes go to the fork, and the Loop updates that component's `url` in `components.json` to match.
- After syncing, the source version is compared with the running one: newer source → "ready to iterate"; newer upstream (origin) → asks you to update the source first, without blocking iteration on the local code.
## Build and test

```powershell
dotnet build OpenLoop.slnx
dotnet test tests\OpenLoop.Core.Tests
dotnet test tests\OpenLoop.Service.Tests
dotnet test tests\OpenLoop.App.Tests
```

Tests for the chat control live in the sibling repo: `dotnet test ..\ChatFlow\ChatFlow.Tests`.

A Debug build copies the A/I outputs into `backends\` under the shell output directory. Release/published artifacts contain only the shell; `backends\` is filled by the iteration pipeline.

## Run

```powershell
Stop-Process -Name OpenLoop -Force -ErrorAction SilentlyContinue
Start-Process src\OpenLoop.App\bin\Debug\net10.0-windows\OpenLoop.exe -WorkingDirectory <repo root>
```

Configuration lives in `%APPDATA%\OpenLoop\settings.json` (`baseUrl`, `model`, encrypted key, workspace, projects). When the key is empty, `OPENROUTER_API_KEY` or `OPENAI_API_KEY` is used. Runtime state, traces and the ledger go to `.openloop/` in the workspace; binary versions plus Puppet endpoint/key live in `%APPDATA%\OpenLoop\`.

Defaults: `https://openrouter.ai/api/v1` with `openrouter/free`.

## Documentation

- [CHARTER.md](CHARTER.md) — roles, permission boundaries, versioning and swap order (Chinese)
- [docs/IMPLEMENTATION.md](docs/IMPLEMENTATION.md) — architecture and milestones (Chinese)
- [docs/DESIGN-DUAL-PROCESS.md](docs/DESIGN-DUAL-PROCESS.md) — dual-process design: process shapes, channels, state ownership (Chinese)
- [docs/DESIGN-VERSIONING.md](docs/DESIGN-VERSIONING.md) — version graph, fingerprint cascade, iteration flow (Chinese)
- [docs/DESIGN-TASK-SOURCING.md](docs/DESIGN-TASK-SOURCING.md) — where eval tasks come from (Chinese)
- [docs/DESIGN-AGENTS-LAYERED.md](docs/DESIGN-AGENTS-LAYERED.md) — AGENTS.md / AGENTS.2.md layering (Chinese)
- [docs/DESIGN-INIT.md](docs/DESIGN-INIT.md) — `/init` workspace initialisation (Chinese)
- [docs/CONFORMANCE.md](docs/CONFORMANCE.md) — language-neutral contracts and test vectors
- [docs/DESIGN-ASSET-OWNERSHIP.md](docs/DESIGN-ASSET-OWNERSHIP.md) — iterable assets: ownership, versioning, dependency topology (Chinese)
- [docs/DESIGN-BOT-MODE.md](docs/DESIGN-BOT-MODE.md) — OpenBot headless startup mode (Chinese)
- [docs/DESIGN-OPENUI.md](docs/DESIGN-OPENUI.md) — OpenUI/LoopApp: agent-generated web UI (Chinese)
- [docs/DESIGN-TCF.md](docs/DESIGN-TCF.md) — TargetCentricFacility: left-pane editor and target tools (Chinese)
- [docs/DESIGN-TOKEN-SAVING.md](docs/DESIGN-TOKEN-SAVING.md) — built-in token saving: skeleton reading, tool output compression (Chinese)
- [docs/AUDIT-PARITY.md](docs/AUDIT-PARITY.md) — A/I and WinForms/Web parity audit (Chinese)
- [docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md](docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md) — TCF glTF 3D file creation research

## License
[MIT](LICENSE)
