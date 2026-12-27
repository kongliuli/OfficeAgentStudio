# OfficeAgentStudio — Autonomous Codex Loop Spec (v0.4 -> v1.0)

## Execution Environment & Hard Rules
- **Repository**: `V:\ws\active\suites\suite-office-agent\OfficeAgentStudio`
- **Target Branch**: `codex/loop-v1-release` (create from current HEAD in M1 if not yet created; NEVER commit on `main`).
- **Isolated Port**: `5180` (do NOT bind `5080` or kill unrelated processes).
- **Toolchains**: `dotnet 11.0.100`, `node v26.13.0`, `git 2.55.0`. Do NOT call `pnpm` (missing) or bare `python` (Microsoft Store stub — use `uv run` if Python is ever needed).
- **Zero-Human Boundary**:
  - After each milestone passes `gate.mjs`, commit cleanly on branch `codex/loop-v1-release` and push with `git push -u origin codex/loop-v1-release` (never force-push or push directly to `main`; never publish GitHub Releases automatically).
  - Do NOT ask the user questions.
  - Do NOT touch credentials, external paid APIs, or files outside this repository.
  - Always ignore `.codex-loop/logs/` (ensure `.codex-loop/logs/` is ignored or not staged when committing).

## Milestones

### M1 — Baseline Verification, Branch Setup & Security Hardening
- Ensure branch `codex/loop-v1-release` exists and is checked out.
- Audit `src/Studio.Host` for:
  - Path traversal / symlink escapes in workspace, import, export, and cold-repo handling.
  - ZIP bomb / XXE protections in `OoxmlCanonicalizer` / `ArchiveSafetyGuard` and upload size limits.
  - SEP-2322 approval token tampering, TTL expiry, and atomic CAS single-use concurrency.
  - Unbounded inputs on MCP tool arguments and HTTP endpoints.
- Fix any real defects discovered.
- Add `tests/Studio.Host.Tests/V05SecurityTests.cs` covering all four categories above.
- **Gate**: `node .codex-loop/gate.mjs --milestone M1`

### M2 — Complex Office Stress Fixtures & Round-Trip/Rollback Tests
- Build deterministic, committed generator or fixture files (small binary size, zero external network) under `tests/Studio.Host.Tests/Fixtures/` or generated in-test via OpenXML / PdfPig-compatible helpers covering:
  - Multi-sheet `.xlsx` with formulas, cross-sheet references, and read-only lock metadata.
  - `.docx` with multi-paragraph tracked changes (`<w:ins>`/`<w:del>`), comments, tables, and mixed-style runs.
  - Multi-page `.pdf` with structured table/text content and hidden/steganographic text detection sample.
  - 10-slide `.pptx` with tables, overlapping shapes, and text overflow trigger sample.
- Add `tests/Studio.Host.Tests/V05StressFixtureTests.cs` testing inspect, edit, hot/cold git commit, semantic diff, and rollback round-trip across all four formats.
- **Gate**: `node .codex-loop/gate.mjs --milestone M2`

### M3 — 24 MCP Tools Contract & SEP-2322 Adversarial Tests
- Verify all 24 atomic MCP tool schemas across both `--stdio` (`scripts/test-stdio.mjs`) and Streamable HTTP `POST /mcp` on port `5180`.
- Add automated assertions covering:
  - Dynamic tool filtering by active mode (`excel`, `word`, `pdf`, `ppt`, `split`).
  - Malformed JSON/missing required arguments return structured errors (never 500 stack traces).
  - SEP-2322 `input_required` enforcement for destructive ops (delete sheet/row/col/slide, locked workbook write, unconfirmed rollback), rejecting tampered SHA-256 args, expired TTL, and double-replay CAS consumption.
- Extend `scripts/test-stdio.mjs` (or add `tests/Studio.Host.Tests/McpContractTests.cs`) while preserving backward compatibility.
- **Gate**: `node .codex-loop/gate.mjs --milestone M3`

### M4 — Portable Publish Hardening & Isolated Boot Smoke
- Harden `scripts/publish-local.ps1` (deterministic exit codes, clean output check, version metadata).
- Build/publish local `Studio.Host.exe` into `publish/` (ensure `publish/` is in `.gitignore`).
- Add `scripts/smoke-published.mjs` that launches the published executable on `http://127.0.0.1:5180`, polls health/readiness, probes all 4 view routes (`excel`, `word`, `pdf`, `ppt`, `split`), hits `/mcp` initialize + tools/list, and cleanly terminates the spawned PID in `finally`!
- **Gate**: `node .codex-loop/gate.mjs --milestone M4`

### M5 — Release Polish & Automated Headless Screenshots
- Update `README.md` (Chinese), create `README.en.md` (English), `CHANGELOG.md` (v0.1 -> v1.0.0), and `docs/QUICKSTART.md`.
- Add/run an automated headless Edge/Playwright capture script (if Edge/Playwright available locally; if not, generate clean SVG/HTML fallback architecture & workflow diagrams in `docs/screenshots/` and document cleanly) so `docs/screenshots/` contains >= 3 real non-empty visual assets (`excel`, `pdf-split`, `word-or-ppt`).
- **Gate**: `node .codex-loop/gate.mjs --milestone M5`

### M6 — Full Regression Gate & Handoff Package
- Run full suite: `dotnet test OfficeAgentStudio.sln --nologo`, `node scripts/test-stdio.mjs`, and `node scripts/smoke-published.mjs` (plus E2E scripts if headless browser is present).
- Write `HANDOFF_RELEASE.md` summarizing:
  - Test counts & verification outputs.
  - All security/stress fixes applied on `codex/loop-v1-release`.
  - Exact 1-click commands for the human to review diff, `git push`, tag `v1.0.0`, and publish GitHub Release with `publish/` zip.
- **Gate**: `node .codex-loop/gate.mjs --milestone M6`
