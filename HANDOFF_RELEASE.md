# OfficeAgentStudio v1.0 Release Handoff

Branch `codex/loop-v1-release` contains the v1.0 release work. The branch is pushed to the configured `origin` remote. This handoff intentionally stops before creating a GitHub Release or publishing an external artifact.

## Verified evidence

- `dotnet test OfficeAgentStudio.sln --nologo` passes 33 tests.
- `node scripts/test-stdio.mjs` passes ping, server discovery, and tools/list with 32 tools.
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/publish-local.ps1` creates the ignored `publish/Studio.Host.exe` output.
- `node scripts/smoke-published.mjs` passes the published health probe, `/excel`, `/word`, `/pdf`, `/ppt`, and `/split` routes, plus MCP initialize and tools/list on port 5180.
- `node .codex-loop/gate.mjs --all` is the final combined gate for M1 through M6.

## Included hardening

M1 adds coverage for path traversal, reserved document identifiers, bounded ZIP/XML parsing, approval argument hashes, TTL behavior, and single-use CAS consumption. M2 adds deterministic cross-sheet Excel, tracked Word, multi-page PDF, ten-slide PowerPoint, and SQLite history fixtures. M3 fixes the stdio method discriminator and verifies the complete MCP surface. M4 makes local publish paths repository-relative and gives the smoke test a `finally` cleanup for its spawned process. M5 provides bilingual release documentation and three offline SVG architecture diagrams.

## One-click review and push commands

```powershell
Set-Location V:\ws\active\suites\suite-office-agent\OfficeAgentStudio
git switch codex/loop-v1-release
git status --short --branch
git log --oneline -6
git diff main...codex/loop-v1-release
# Review the diff, then push any approved follow-up changes
git push -u origin codex/loop-v1-release
```

## Tag and GitHub Release commands

Run these only after a human has reviewed the diff and the generated `publish/` directory. The commands are intentionally documented for review and are not executed by the loop.

```powershell
git tag -a v1.0.0 -m "OfficeAgentStudio v1.0.0"
git push origin v1.0.0
Compress-Archive -Path publish/* -DestinationPath OfficeAgentStudio-v1.0.0-win-x64.zip -Force
gh release create v1.0.0 OfficeAgentStudio-v1.0.0-win-x64.zip --title "OfficeAgentStudio v1.0.0" --generate-notes
```

The release archive and `publish/` output remain local until those commands are explicitly reviewed and run by a human.
