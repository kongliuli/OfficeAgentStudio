// src/Studio.Host/wwwroot/ppt-app.js
// Standalone PptAgent Workbench powered by Studio.Web.Core (zero Excel/Word/PDF dependencies)

import { PptDeckViewer } from './adapters/ppt-viewer.js?v=2.1.1';
import { setLocale as setLegacyLocale, t as tLegacy } from './i18n.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  getLocale,
  t,
  el,
  clear
} from './web-core/index.js?v=2.1.1';

registerMessages({
  'zh-CN': {
    'ppt.present': '演示预览',
    'ppt.presentTitle': '进入 16:9 全屏演示预览模式',
    'ppt.audit.title': 'PPT 版式体检',
    'ppt.audit.sub': '自动检测溢出、重叠、对齐、留白、层级与配色问题',
    'ppt.audit.refresh': '重新体检',
    'ppt.audit.overlayToggle': '画布高亮问题',
    'ppt.audit.fixAllAi': 'AI 一键优化全部',
    'ppt.audit.allClean': '太棒了！当前幻灯片未发现明显版式问题。',
    'ppt.audit.fixBtn': '一键修复',
    'ppt.audit.askAiBtn': 'AI 修复',
    'ppt.audit.fixFailedToast': '该问题暂不支持自动修复，请点击 AI 修复'
  },
  'en-US': {
    'ppt.present': 'Present',
    'ppt.presentTitle': 'Enter 16:9 presentation preview mode',
    'ppt.audit.title': 'PPT Layout Audit',
    'ppt.audit.sub': 'Checks overflow, overlap, alignment, whitespace, hierarchy & color contrast',
    'ppt.audit.refresh': 'Re-scan',
    'ppt.audit.overlayToggle': 'Highlight on Stage',
    'ppt.audit.fixAllAi': 'Fix All with AI',
    'ppt.audit.allClean': 'Looking great! No layout issues detected across the deck.',
    'ppt.audit.fixBtn': 'Quick Fix',
    'ppt.audit.askAiBtn': 'AI Fix',
    'ppt.audit.fixFailedToast': 'Could not auto-fix this issue; try AI Fix'
  }
});

setLegacyLocale(getLocale());

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'ppt-main';
const initialDocId = params.get('doc') || 'deck-q4-01';
const initialBranchId = params.get('branch') || 'main';

let pptViewer = null;
let shellCtx = null;
let latestDiagnostics = { score: 100, issues: [] };
let healthScoreEl = null;
let auditListEl = null;
let btnAuditOverlay = null;

async function fetchAndSyncServerAudit() {
  if (!pptViewer || !shellCtx) return;
  const docId = shellCtx.documentId;
  try {
    const res = await fetch(`/api/ppt/audit?documentId=${encodeURIComponent(docId)}`);
    if (res.ok) {
      const data = await res.json();
      const audit = data.audit ?? data;
      pptViewer.setServerAuditWarnings(audit?.warnings ?? []);
      shellCtx.appendTrace('ppt.audit', audit);
    }
  } catch { /* ignore */ }
  renderAuditPanel();
}

function renderAuditPanel() {
  if (!pptViewer || !auditListEl) return;
  latestDiagnostics = pptViewer.computeLayoutDiagnostics();
  const { score, issues } = latestDiagnostics;

  shellCtx?.setTabCount('audit', issues.length);

  if (healthScoreEl) {
    healthScoreEl.textContent = `${score}`;
    healthScoreEl.className = `ppt-health-pill ${score >= 85 ? 'good' : score >= 65 ? 'warn' : 'bad'}`;
  }
  if (btnAuditOverlay) {
    btnAuditOverlay.classList.toggle('is-active', Boolean(pptViewer.showAuditOverlay));
  }

  clear(auditListEl);
  if (issues.length === 0) {
    auditListEl.appendChild(
      el('div', { className: 'ppt-audit-empty', text: t('ppt.audit.allClean') })
    );
    return;
  }

  for (const issue of issues) {
    const catLabel = tLegacy(`ppt.audit.cat.${issue.category || 'alignment'}`);
    const actions = [];
    if (issue.canAutoFix) {
      actions.push(el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-soft oas-btn-sm',
        text: t('ppt.audit.fixBtn'),
        on: {
          click: async (e) => {
            e.stopPropagation();
            const ok = await pptViewer.applyQuickFix(issue);
            if (ok) await fetchAndSyncServerAudit();
            else shellCtx?.showToast(t('ppt.audit.fixFailedToast'), 'warn');
          }
        }
      }));
    }
    actions.push(el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      text: t('ppt.audit.askAiBtn'),
      on: {
        click: (e) => {
          e.stopPropagation();
          shellCtx?.dispatchAiPrompt(`/ppt-polish-and-audit ${issue.message}`);
        }
      }
    }));

    const card = el('div', {
      className: `ppt-audit-card severity-${issue.severity || 'warn'}`,
      on: {
        click: () => {
          pptViewer.showAuditOverlay = true;
          pptViewer.applyFocusShape({
            documentId: shellCtx?.documentId || initialDocId,
            slideNumber: issue.slideNumber,
            shapeId: issue.shapeId || null
          });
          btnAuditOverlay?.classList.add('is-active');
        }
      }
    },
      el('div', { className: 'ppt-audit-card-head' },
        el('span', { className: 'ppt-audit-cat', text: catLabel }),
        el('span', { className: 'ppt-audit-meta', text: `#${issue.slideNumber}${issue.shapeId ? ` · ${issue.shapeId}` : ''}` })
      ),
      el('div', { className: 'ppt-audit-msg', text: issue.message }),
      el('div', { className: 'ppt-audit-actions' }, ...actions)
    );
    auditListEl.appendChild(card);
  }
}

function buildAuditTab(panelEl) {
  if (!panelEl) return;
  healthScoreEl = el('div', { className: 'ppt-health-pill good', text: '100' });
  btnAuditOverlay = el('button', {
    type: 'button',
    className: 'oas-btn oas-btn-soft oas-btn-sm',
    'data-i18n': 'ppt.audit.overlayToggle',
    text: t('ppt.audit.overlayToggle'),
    on: {
      click: () => {
        if (!pptViewer) return;
        pptViewer.showAuditOverlay = !pptViewer.showAuditOverlay;
        if (pptViewer.projection) pptViewer.render(pptViewer.projection);
        renderAuditPanel();
      }
    }
  });
  const btnRefresh = el('button', {
    type: 'button',
    className: 'oas-btn oas-btn-soft oas-btn-sm',
    'data-i18n': 'ppt.audit.refresh',
    text: t('ppt.audit.refresh'),
    on: {
      click: async () => {
        await pptViewer?.load();
        await fetchAndSyncServerAudit();
      }
    }
  });
  const btnFixAll = el('button', {
    type: 'button',
    className: 'oas-btn oas-btn-accent-soft oas-btn-sm',
    'data-i18n': 'ppt.audit.fixAllAi',
    text: t('ppt.audit.fixAllAi'),
    on: {
      click: () => {
        const summary = latestDiagnostics.issues.slice(0, 6).map((i) => i.message).join('；');
        shellCtx?.dispatchAiPrompt(`/ppt-polish-and-audit ${summary || t('product.ppt.prompt1')}`);
      }
    }
  });

  auditListEl = el('div', { className: 'ppt-audit-list' });

  panelEl.appendChild(
    el('div', { className: 'ppt-audit-panel-wrap' },
      el('div', { className: 'oas-panel-header' },
        el('div', { className: 'oas-panel-title-group' },
          el('div', { className: 'oas-panel-title', 'data-i18n': 'ppt.audit.title', text: t('ppt.audit.title') }),
          el('div', { className: 'oas-panel-sub', 'data-i18n': 'ppt.audit.sub', text: t('ppt.audit.sub') })
        ),
        healthScoreEl
      ),
      el('div', { className: 'ppt-audit-toolbar' }, btnRefresh, btnAuditOverlay, btnFixAll),
      auditListEl
    )
  );
}

mountStudioShell({
  container: document.getElementById('studio-root'),
  workspaceId,
  documentId: initialDocId,
  branchId: initialBranchId,
  adapter: {
    kind: 'ppt',
    defaultDocId: 'deck-q4-01',
    extraTabs: [
      { id: 'audit', icon: '✦', labelKey: 'panel.tab.audit', hasCount: true, insertAt: 1 }
    ],

    renderTopbarExtras() {
      const btnPresent = el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-primary',
        'data-i18n': 'ppt.present',
        'data-i18n-title': 'ppt.presentTitle',
        title: t('ppt.presentTitle'),
        text: t('ppt.present'),
        on: { click: () => pptViewer?.openPresentationMode() }
      });
      return { right: [btnPresent] };
    },

    async mount(container, ctx) {
      shellCtx = ctx;
      const pptHost = el('div', { id: 'ppt-app', className: 'ppt-stage-host' });
      container.appendChild(pptHost);

      buildAuditTab(ctx.getPanelContainer('audit'));

      pptViewer = new PptDeckViewer({
        container: pptHost,
        workspaceId: ctx.workspaceId,
        branchId: ctx.branchId,
        documentId: ctx.documentId,
        onTrace: (tag, detail) => ctx.appendTrace(tag, detail),
        onMutated: () => ctx.refreshTimeline(),
        onToast: (msg, tone) => ctx.showToast(msg, tone),
        onDeckUpdated: () => renderAuditPanel()
      });

      await pptViewer.load();
      await fetchAndSyncServerAudit();
    },

    async loadDocument(docId, branchId) {
      if (!pptViewer) return;
      pptViewer.branchId = branchId;
      pptViewer.setDocument(docId);
      await pptViewer.load();
      await fetchAndSyncServerAudit();
    },

    async applySnapshot(snapshotJson) {
      if (!pptViewer || !snapshotJson) return;
      try {
        pptViewer.applyDeckProjection({
          documentId: shellCtx?.documentId || initialDocId,
          projection: JSON.parse(snapshotJson)
        });
      } catch { /* ignore */ }
    },

    jumpToAnchor(anchor, meta) {
      if (!pptViewer) return;
      const text = String(anchor || '');
      const slideMatch = /^s(\d+)_sh/i.exec(text) || /(?:slide|第)\s*(\d+)/i.exec(text);
      const slideNum = slideMatch ? Number(slideMatch[1]) : Number(meta?.slideNumber || 0);
      pptViewer.applyFocusShape({
        documentId: shellCtx?.documentId || initialDocId,
        slideNumber: slideNum > 0 ? slideNum : pptViewer.activeSlideNumber,
        shapeId: /^s\d+_sh/i.test(text) ? text : null
      });
    },

    exportDocument(docId) {
      window.open(`/api/ppt/export?documentId=${encodeURIComponent(docId)}`, '_blank', 'noopener');
    },

    onLocaleChange(locale) {
      setLegacyLocale(locale);
      if (pptViewer?.projection) {
        pptViewer.render(pptViewer.projection);
        renderAuditPanel();
      }
    },

    async onRealtimeMessage(msg) {
      const method = msg?.method || msg?.type;
      const payload = msg?.params ?? msg?.payload ?? {};
      if (!pptViewer) return;

      if (method === 'ppt_render_deck') {
        if (payload?.documentId) shellCtx?.setDocumentId(payload.documentId);
        pptViewer.applyDeckProjection(payload);
        shellCtx?.animateLivePointer({
          visible: true,
          phase: 'executing',
          label: tLegacy('replay.demo.ppt2'),
          anchor: payload.focusShapeId || ''
        });
        setTimeout(() => shellCtx?.animateLivePointer({ visible: false }), 1200);
        await shellCtx?.refreshTimeline();
        return;
      }

      if (method === 'ppt_focus_shape') {
        if (payload?.documentId) shellCtx?.setDocumentId(payload.documentId);
        pptViewer.applyFocusShape(payload);
        shellCtx?.animateLivePointer({
          visible: true,
          phase: 'reading',
          label: payload.statusLabel || tLegacy('replay.demo.ppt1'),
          anchor: payload.shapeId || ''
        });
      }
    }
  }
});
