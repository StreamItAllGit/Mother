# Project Context: Mother

- **Human-Authored Trial (2026-12-19–26):** Finalized code/art/models/public text are Stream-authored; Miles makes concepts/drafts & runs requested automation ([Std 20](file:///D:/Projects/Personal/_DevBible/20_AGENT_GOVERNANCE.md)).
- **Role:** Universal Pluggable Shared Suite Daemon (`:5100`), Gateway & Watchdog (`v0.3.0 -> v0.4.0` Beta, `MPL-2.0`).
- **Boundaries:** Code/tests live in `Dev\` (`APP_ISOLATED_TEST=1` isolated tests); canonical prod (`%LOCALAPPDATA%\Programs\StreamItAll\Mother\Mother\`), `Foundation\`, and Dev Bible standards are read-only.

## 1. Root Quartet & State
- [README.md](../README.md) | [FEATURES.md](docs/FEATURES.md) | [ROADMAP.md](docs/ROADMAP.md) | [CHANGELOG.md](../CHANGELOG.md) | [SECURITY.md](../.github/SECURITY.md) | [CONTRIBUTING.md](../.github/CONTRIBUTING.md) | [active.state](../active.state) | [LICENSE](../LICENSE)

## 2. Manual Shelf (`Dev\docs\`)
- **Charter & Design:** [CHARTER.md](docs/CHARTER.md) | [DESIGN.md](docs/DESIGN.md) ([ShellAndUX](docs/DESIGN.ShellAndUX.md), [Onboarding](docs/DESIGN.OnboardingAndDiscovery.md), [Coexistence](docs/DESIGN.CoexistenceAndSupervision.md), [Updates](docs/DESIGN.UpdatesAndResilience.md))
- [ARCHITECTURE.md](docs/ARCHITECTURE.md) | [INTERFACES.md](docs/INTERFACES.md) | [USER_GUIDE.md](docs/USER_GUIDE.md) | [OPERATIONS.md](docs/OPERATIONS.md)
- Local-only plans & reports (gitignored): `Dev/docs/plans/`, `Dev/docs/reports/`

## 3. Governance, Discord & Notion
- **Standards & QA:** Dev Bible standards (read-only) | Dual-gate plan and build review | Unit & log QA | Docs sync
- **Discord & Notion:** Release-only `/post` via `active.state` `discordPost` tagging `@StreamDoesDev` (human-gated); Notion `<NOTION_PROJECT_PAGE_ID>` / `<NOTION_TASK_LIST_COLLECTION>` (manual-only; local IDs in gitignored `Dev/data/notion_hub.local.json`)
