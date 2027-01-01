// src/Studio.Host/wwwroot/ppt-app.js
// Standalone 智办演示 (PptAgent) workbench entrypoint
import { PptDeckViewer } from './adapters/ppt-viewer.js?v=2.1.1';
import { createStandaloneWorkbench, escapeHtml } from './workbench-shell.js?v=2.1.1';
import { t } from './i18n.js?v=2.1.1';

const pptHost = document.getElementById('ppt-app');
const btnPresentTop = document.getElementById('btn-ppt-present-top');
const btnExportPptTop = document.getElementById('btn-export-ppt-top');
const auditBadgeEl = document.getElementById('ppt-audit-badge');
const healthScoreEl = document.getElementById('ppt-health-score');
const auditListEl = document.getElementById('ppt-audit-list');
const btnAuditRefresh = document.getElementById('btn-audit-refresh');
const btnAuditOverlay = document.getElementById('btn-audit-overlay');
const btnAuditFixAll = document.getElementById('btn-audit-fix-all');

let pptViewer = null;
let latestDiagnostics = { score: 100, issues: [] };

const wb = createStandaloneWorkbench({
  kind: 'ppt',
  onLoadDocument: async (docId) => {
    if (!pptViewer) return;
    pptViewer.setDocument(docId);
    await pptViewer.load();
  },
  onApplySnapshotPreview: async (snapshotJson) => {
    if (!pptViewer) return;
    try {
      pptViewer.applyDeckProjection({
        documentId: wb.getState().documentId,
        projection: JSON.parse(snapshotJson)
      });
    } catch { /* ignore */ }
  },
  onBranchChanged: (nextBranchId) => {
    if (pptViewer) pptViewer.branchId = nextBranchId;
  },
  onLocaleChanged: () => {
    if (pptViewer?.projection) {
      pptViewer.render(pptViewer.projection);
      renderAuditPanel();
    }
  },
  onReplayNavigate: (frame) => {
    if (!pptViewer) return;
    const anchor = String(frame?.targetAnchor || frame?.anchor || '');
    const slideMatch = /^s(\d+)_sh/i.exec(anchor) || /(?:slide|第)\s*(\d+)/i.exec(anchor);
    const slideNum = slideMatch ? Number(slideMatch[1]) : Number(frame?.slideNumber || 0);
    pptViewer.applyFocusShape({
      documentId: wb.getState().documentId,
      slideNumber: slideNum > 0 ? slideNum : pptViewer.activeSlideNumber,
      shapeId: /^s\d+_sh/i.test(anchor) ? anchor : null
    });
  },
  onWsEvents: {
    onPptRender: async (payload) => {
      if (!pptViewer) return;
      if (payload?.documentId) wb.setDocumentId(payload.documentId);
      pptViewer.applyDeckProjection(payload);
      wb.replayEngine.animateLivePointer({
        visible: true,
        phase: 'executing',
        label: t('replay.demo.ppt2'),
        anchor: payload.focusShapeId || ''
      });
      setTimeout(() => wb.replayEngine.animateLivePointer({ visible: false }), 1200);
      await wb.refreshTimeline();
    },
    onPptFocus: async (payload) => {
      if (!pptViewer) return;
      if (payload?.documentId) wb.setDocumentId(payload.documentId);
      pptViewer.applyFocusShape(payload);
      wb.replayEngine.animateLivePointer({
        visible: true,
        phase: 'reading',
        label: payload.statusLabel || t('replay.demo.ppt1'),
        anchor: payload.shapeId || ''
      });
    }
  }
});

function renderAuditPanel() {
  if (!pptViewer || !auditListEl) return;
  latestDiagnostics = pptViewer.computeLayoutDiagnostics();
  const { score, issues } = latestDiagnostics;

  if (auditBadgeEl) {
    auditBadgeEl.textContent = String(issues.length);
    auditBadgeEl.classList.toggle('has-warn', issues.length > 0);
  }
  if (healthScoreEl) {
    healthScoreEl.textContent = `${score}`;
    healthScoreEl.className = `ppt-health-pill ${score >= 85 ? 'good' : score >= 65 ? 'warn' : 'bad'}`;
  }
  if (btnAuditOverlay) {
    btnAuditOverlay.classList.toggle('active', Boolean(pptViewer.showAuditOverlay));
  }

  if (issues.length === 0) {
    auditListEl.innerHTML = `<div class="wb-section-card"><div class="wb-empty-note">${escapeHtml(t('ppt.audit.allClean'))}</div></div>`;
    return;
  }

  auditListEl.innerHTML = '';
  for (const issue of issues) {
    const card = document.createElement('div');
    card.className = `ppt-audit-card severity-${issue.severity || 'warn'}`;
    const catLabel = t(`ppt.audit.cat.${issue.category || 'alignment'}`);
    card.innerHTML = `
      <div class="ppt-audit-card-head">
        <span class="ppt-audit-cat">${escapeHtml(catLabel)}</span>
        <span class="pdf-muted">#${issue.slideNumber}${issue.shapeId ? ` · ${escapeHtml(issue.shapeId)}` : ''}</span>
      </div>
      <div class="ppt-audit-msg">${escapeHtml(issue.message)}</div>
      <div class="ppt-audit-actions">
        ${issue.canAutoFix ? `<button type="button" class="soft-btn ppt-fix-one-btn">${escapeHtml(t('ppt.audit.fixBtn'))}</button>` : ''}
        <button type="button" class="soft-btn ppt-ai-fix-btn">${escapeHtml(t('ppt.audit.askAiBtn'))}</button>
      </div>
    `;

    card.addEventListener('click', (e) => {
      if (e.target.closest('button')) return;
      pptViewer.showAuditOverlay = true;
      pptViewer.applyFocusShape({
        documentId: wb.getState().documentId,
        slideNumber: issue.slideNumber,
        shapeId: issue.shapeId || null
      });
      if (btnAuditOverlay) btnAuditOverlay.classList.add('active');
    });

    card.querySelector('.ppt-fix-one-btn')?.addEventListener('click', async () => {
      const ok = await pptViewer.applyQuickFix(issue);
      if (ok) {
        await fetchAndSyncServerAudit();
      } else {
        wb.showToast(t('ppt.audit.fixFailedToast'), 'info');
      }
    });

    card.querySelector('.ppt-ai-fix-btn')?.addEventListener('click', () => {
      wb.dispatchAiPrompt(`/ppt-polish-and-audit ${issue.message}`);
    });

    auditListEl.appendChild(card);
  }
}

const initialState = wb.getState();
pptViewer = new PptDeckViewer({
  container: pptHost,
  workspaceId: initialState.workspaceId,
  branchId: initialState.branchId,
  documentId: initialState.documentId,
  onTrace: wb.appendTrace,
  onMutated: () => wb.refreshTimeline(),
  onToast: wb.showToast,
  onDeckUpdated: () => renderAuditPanel()
});

btnPresentTop?.addEventListener('click', () => {
  pptViewer?.openPresentationMode();
});

btnExportPptTop?.addEventListener('click', () => {
  const docId = wb.getState().documentId;
  window.open(`/api/ppt/export?documentId=${encodeURIComponent(docId)}`, '_blank', 'noopener');
});

async function fetchAndSyncServerAudit() {
  if (!pptViewer) return;
  const docId = wb.getState().documentId;
  try {
    const res = await fetch(`/api/ppt/audit?documentId=${encodeURIComponent(docId)}`);
    if (res.ok) {
      const data = await res.json();
      const audit = data.audit ?? data;
      pptViewer.setServerAuditWarnings(audit?.warnings ?? []);
      wb.appendTrace('ppt.audit', audit);
    }
  } catch { /* ignore */ }
  renderAuditPanel();
}

btnAuditRefresh?.addEventListener('click', async () => {
  await pptViewer.load();
  await fetchAndSyncServerAudit();
});

btnAuditOverlay?.addEventListener('click', () => {
  if (!pptViewer) return;
  pptViewer.showAuditOverlay = !pptViewer.showAuditOverlay;
  if (pptViewer.projection) pptViewer.render(pptViewer.projection);
  renderAuditPanel();
});

btnAuditFixAll?.addEventListener('click', () => {
  const summary = latestDiagnostics.issues.slice(0, 6).map((i) => i.message).join('；');
  wb.dispatchAiPrompt(`/ppt-polish-and-audit ${summary || t('app.ppt.prompt1')}`);
});

(async () => {
  await pptViewer.load();
  await fetchAndSyncServerAudit();
  await wb.refreshDocumentCatalog();
  await wb.refreshTimeline();
})();
