// src/Studio.Host/wwwroot/ppt-app.js
// Standalone 智办演示 (PptAgent) workbench entrypoint
import { PptDeckViewer } from './adapters/ppt-viewer.js?v=2.1.1';
import { createStandaloneWorkbench, escapeHtml } from './workbench-shell.js?v=2.1.1';
import { t } from './i18n.js?v=2.1.1';

const pptHost = document.getElementById('ppt-app');
const btnOutlineOpen = document.getElementById('btn-ppt-outline-open');
const outlineModal = document.getElementById('ppt-outline-modal');
const btnCloseOutlineModal = document.getElementById('btn-close-outline-modal');
const btnCancelOutlineModal = document.getElementById('btn-cancel-outline-modal');
const btnFillSampleOutline = document.getElementById('btn-outline-fill-sample');
const btnSubmitOutline = document.getElementById('btn-submit-outline');
const outlineSourceEl = document.getElementById('ppt-outline-source');
const outlineThemeEl = document.getElementById('ppt-outline-theme');
const outlineAgendaEl = document.getElementById('ppt-outline-agenda');
const outlineSummaryEl = document.getElementById('ppt-outline-summary');
const outlineNotesEl = document.getElementById('ppt-outline-notes');
const outlineReplaceEl = document.getElementById('ppt-outline-replace');
const outlineStatusEl = document.getElementById('ppt-outline-status');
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

const SAMPLE_OUTLINE_ZH = `# 2027 智办 AI 演示产品战略汇报
从单点辅助到全链路智能演示工作台

## 核心业务指标
- 年度营收目标: 2.4亿 (同比 +42%)
- 企业活跃客户: 3,800家 (+65%)
- 演示制作提效: 4.5x (平均 8 分钟成稿)
- 客户留存率: 94.2% (行业领先)

## 传统方式 vs 智办演示 v3.0
### 传统手工制作
- 逐页调整排版与对齐耗时严重
- 换肤需要手工修改每个色块和字体
- 演讲备注与排练计时工具割裂
### 智办演示 v3.0
- 长文档/大纲一键生成多版式整套文稿
- OpenXML 母版主题一键实时换肤落盘
- 内置演讲者模式与提词计时闭环

## 季度里程碑规划
| 季度 | 核心交付 | 目标指标 |
| --- | --- | --- |
| Q1 | 演讲者模式与提词控制台 | 全屏 0 故障 |
| Q2 | 母版主题引擎与多套商业皮肤 | 6+ 内置主题 |
| Q3 | 长文档一键成稿技能链路 | 5 秒内生成 |

## 下一步行动计划
- 完成全部核心企业试点客户灰度上线与反馈收集
- 持续扩充行业专属母版与数据图表自动化模板
- 建立端到端版式审计自动修复与质量评分基线`;

function openOutlineModal() {
  if (!outlineModal) return;
  if (outlineStatusEl) outlineStatusEl.textContent = '';
  outlineModal.classList.add('open');
  outlineSourceEl?.focus();
}

function closeOutlineModal() {
  outlineModal?.classList.remove('open');
}

btnOutlineOpen?.addEventListener('click', openOutlineModal);
btnCloseOutlineModal?.addEventListener('click', closeOutlineModal);
btnCancelOutlineModal?.addEventListener('click', closeOutlineModal);
outlineModal?.addEventListener('click', (e) => {
  if (e.target === outlineModal) closeOutlineModal();
});

btnFillSampleOutline?.addEventListener('click', () => {
  if (outlineSourceEl) {
    outlineSourceEl.value = SAMPLE_OUTLINE_ZH;
    outlineSourceEl.focus();
  }
});

btnSubmitOutline?.addEventListener('click', async () => {
  const sourceText = outlineSourceEl?.value?.trim() ?? '';
  if (!sourceText) {
    if (outlineStatusEl) outlineStatusEl.textContent = t('ppt.outline.emptyError');
    wb.showToast(t('ppt.outline.emptyError'), 'warn');
    return;
  }

  const st = wb.getState();
  const themePresetId = outlineThemeEl?.value || 'executive-blue';
  if (btnSubmitOutline) btnSubmitOutline.disabled = true;
  if (outlineStatusEl) outlineStatusEl.textContent = t('ppt.outline.generating');

  try {
    const res = await fetch('/api/ppt/generate-from-outline', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: st.workspaceId,
        branchId: st.branchId,
        documentId: st.documentId,
        sourceText,
        themePresetId,
        includeAgenda: Boolean(outlineAgendaEl?.checked ?? true),
        includeSummary: Boolean(outlineSummaryEl?.checked ?? true),
        generateNotes: Boolean(outlineNotesEl?.checked ?? true),
        replaceExisting: Boolean(outlineReplaceEl?.checked ?? true),
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      const errMsg = payload?.error || `HTTP ${res.status}`;
      if (outlineStatusEl) outlineStatusEl.textContent = errMsg;
      wb.showToast(t('wb.toast.failed', { error: errMsg }), 'error');
      return;
    }

    if (payload.track?.projection && pptViewer) {
      pptViewer.activeSlideNumber = 1;
      pptViewer.selectedShapeId = null;
      pptViewer.selectedMasterPalette = payload.result?.appliedThemeId || themePresetId;
      pptViewer.render(payload.track.projection);
    }

    const themeLabel = t(`ppt.theme.preset.${payload.result?.appliedThemeId || themePresetId}`);
    wb.showToast(t('ppt.outline.success', {
      title: payload.result?.deckTitle || st.documentId,
      count: payload.result?.generatedSlideCount ?? payload.result?.slideCount ?? 0,
      theme: themeLabel
    }), 'success');
    wb.appendTrace('ppt.generate_from_outline', payload.result);
    closeOutlineModal();
    await fetchAndSyncServerAudit();
    await wb.refreshTimeline();
  } catch (err) {
    wb.showToast(t('wb.toast.failed', { error: err?.message || 'network' }), 'error');
  } finally {
    if (btnSubmitOutline) btnSubmitOutline.disabled = false;
  }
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
