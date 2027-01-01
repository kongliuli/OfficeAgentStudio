# `Studio.Web.Core`

Unified zero-build native ES Module frontend core shared across the 4 independent OfficeAgentStudio products:
**ExcelAgent**, **WordAgent**, **PdfAgent**, and **PptAgent**.

## Key Architecture Highlights
- **Zero-Build Native ES Modules**: Direct browser `<script type="module">` imports with no bundler, transpiler, or framework runtime.
- **Modality Adapter Architecture**: Each product host mounts its own canvas editor into the shared shell via `mountStudioShell({ container, adapter })`, with zero `#app-launcher` or `?app=` query-string routing coupling and zero unused vendor bundles.
- **Strict CSP Compliance**: Zero inline event handlers (`on*=`) and zero inline `style="..."` attributes across all HTML, JS, and DOM builders. Runs cleanly under `default-src 'self'; script-src 'self'; style-src 'self'`.
- **Unified Design Tokens**: `styles/tokens.css` defines shared color surfaces, typography, spacing, border radius, elevation, layout dimensions (`--oas-topbar-height: 48px`), and a strict `z-index` scale.
- **Minimalist Contextual Shell**:
  - **48px Topbar**: Product identity, document selector, sync pill, Replay, Import, Export, Language switch, Settings, and Right-Panel toggle.
  - **Docked 4-Tab Contextual Right Panel**: Converges **AI Assistant**, **Version Graph (LayerFS)**, **Skills**, and **Live Cursors** into a single WAI-ARIA tabbed, resizable side panel with zero canvas occlusion.
  - **Bottom Floating Replay Capsule**: Compact bottom-center playback bar (prev, play/pause, next, interactive scrub bar, speed `0.5x`/`1x`/`2x`, close) that never blocks top viewer toolbars.
- **Live Bilingual i18n (`zh-CN` / `en-US`)**: 100% key parity, live reload-free switching via `onLocaleChange()`, and `registerMessages()` for product-specific dictionaries.

## Quick Usage

```html
<link rel="stylesheet" href="./styles/tokens.css" />
<link rel="stylesheet" href="./styles/shell.css" />
<link rel="stylesheet" href="./styles/right-panel.css" />
<link rel="stylesheet" href="./styles/replay-capsule.css" />
<link rel="stylesheet" href="./styles/modal.css" />
<div id="app"></div>
<script type="module">
  import { mountStudioShell, registerMessages } from './index.js';

  registerMessages({
    'zh-CN': { 'word.custom.title': '智办文档工作台' },
    'en-US': { 'word.custom.title': 'WordAgent Workbench' }
  });

  mountStudioShell({
    container: document.getElementById('app'),
    adapter: {
      kind: 'word',
      mount(container, ctx) {
        // Mount WordDeepEngine viewer here
      }
    }
  });
</script>
```

## Verification & Tests

```bash
# 1. Static CSP/routing/i18n parity audit & core unit tests (Node.js ESM)
node --test src/Studio.Web.Core/tests/static-audit.test.mjs

# 2. Headless Chromium verification against demo.html over local HTTP
node src/Studio.Web.Core/tests/browser-verify.mjs
```
