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
    'ppt.audit.fixFailedToast': '该问题暂不支持自动修复，请点击 AI 修复',
    'ppt.outline.btn': '大纲生成',
    'ppt.outline.btnTitle': '从长文档或 Markdown 大纲一键生成整套演示文稿',
    'ppt.outline.modalTitle': '长文档 / 大纲一键生成整套演示文稿',
    'ppt.outline.modalSub': '粘贴 Markdown 大纲或长文本，自动拆分封面、目录、指标卡片、双栏对比、表格与总结页，并自动生成演讲者备注',
    'ppt.outline.fillSample': '填入示例大纲',
    'ppt.outline.sourceLabel': '大纲或长文档内容',
    'ppt.outline.sourcePh': '# 汇报主标题...',
    'ppt.outline.themeLabel': '母版主题风格',
    'ppt.outline.optAgenda': '自动生成目录页',
    'ppt.outline.optSummary': '自动生成总结与行动页',
    'ppt.outline.optNotes': '自动填充演讲者备注',
    'ppt.outline.optReplace': '替换当前演示文稿页面',
    'ppt.outline.generateBtn': '一键生成整套演示文稿',
    'ppt.outline.generating': '正在生成整套演示文稿…',
    'ppt.outline.emptyError': '请先输入大纲或长文档内容',
    'ppt.outline.success': '✓ 已生成《{title}》（共 {count} 页 · 主题 {theme}）',
    'ppt.theme.preset.executive-blue': '商务蓝',
    'ppt.theme.preset.tech-cyber': '科技极光',
    'ppt.theme.preset.emerald-finance': '金融翠绿',
    'ppt.theme.preset.academic-serif': '学术典雅',
    'ppt.theme.preset.warm-amber': '暖阳琥珀',
    'ppt.theme.preset.midnight-dark': '深邃暗夜'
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
    'ppt.audit.fixFailedToast': 'Could not auto-fix this issue; try AI Fix',
    'ppt.outline.btn': 'Outline → Deck',
    'ppt.outline.btnTitle': 'Generate a complete presentation from a Markdown outline or long document',
    'ppt.outline.modalTitle': 'Generate Presentation from Outline / Long Document',
    'ppt.outline.modalSub': 'Paste a Markdown outline or long text to auto-generate cover, agenda, KPI cards, two-column comparisons, tables, summary, and speaker notes',
    'ppt.outline.fillSample': 'Fill Sample Outline',
    'ppt.outline.sourceLabel': 'Outline or Document Text',
    'ppt.outline.sourcePh': '# Presentation Title...',
    'ppt.outline.themeLabel': 'Master Theme Preset',
    'ppt.outline.optAgenda': 'Include Agenda Slide',
    'ppt.outline.optSummary': 'Include Summary & Next Steps',
    'ppt.outline.optNotes': 'Auto-Generate Speaker Notes',
    'ppt.outline.optReplace': 'Replace Existing Slides',
    'ppt.outline.generateBtn': 'Generate Complete Deck',
    'ppt.outline.generating': 'Generating presentation deck…',
    'ppt.outline.emptyError': 'Please enter an outline or document text first',
    'ppt.outline.success': '✓ Generated "{title}" ({count} slides · Theme: {theme})',
    'ppt.theme.preset.executive-blue': 'Executive Blue',
    'ppt.theme.preset.tech-cyber': 'Tech Aurora',
    'ppt.theme.preset.emerald-finance': 'Emerald Finance',
    'ppt.theme.preset.academic-serif': 'Academic Classic',
    'ppt.theme.preset.warm-amber': 'Warm Amber',
    'ppt.theme.preset.midnight-dark': 'Midnight Dark'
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
let outlineModal = null;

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

function buildOutlineModal() {
  const sourceEl = el('textarea', {
    id: 'ppt-outline-source',
    className: 'oas-field-input ppt-outline-textarea',
    rows: 10,
    'data-i18n-placeholder': 'ppt.outline.sourcePh',
    placeholder: t('ppt.outline.sourcePh')
  });
  const themeEl = el('select', { id: 'ppt-outline-theme', className: 'oas-field-input' },
    ...['executive-blue', 'tech-cyber', 'emerald-finance', 'academic-serif', 'warm-amber', 'midnight-dark'].map((id) =>
      el('option', { value: id, 'data-i18n': `ppt.theme.preset.${id}`, text: t(`ppt.theme.preset.${id}`) })
    )
  );
  const agendaEl = el('input', { id: 'ppt-outline-agenda', type: 'checkbox', checked: true });
  const summaryEl = el('input', { id: 'ppt-outline-summary', type: 'checkbox', checked: true });
  const notesEl = el('input', { id: 'ppt-outline-notes', type: 'checkbox', checked: true });
  const replaceEl = el('input', { id: 'ppt-outline-replace', type: 'checkbox', checked: true });
  const statusEl = el('span', { id: 'ppt-outline-status', className: 'cfg-status' });

  const closeModal = () => { outlineModal.hidden = true; };
  const btnSubmit = el('button', {
    id: 'btn-submit-outline',
    type: 'button',
    className: 'oas-btn oas-btn-primary',
    'data-i18n': 'ppt.outline.generateBtn',
    text: t('ppt.outline.generateBtn'),
    on: {
      click: async () => {
        const sourceText = sourceEl.value.trim();
        if (!sourceText) {
          statusEl.textContent = t('ppt.outline.emptyError');
          shellCtx?.showToast(t('ppt.outline.emptyError'), 'warn');
          return;
        }
        const docId = shellCtx?.documentId || initialDocId;
        const themePresetId = themeEl.value || 'executive-blue';
        btnSubmit.disabled = true;
        statusEl.textContent = t('ppt.outline.generating');
        try {
          const res = await fetch('/api/ppt/generate-from-outline', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              workspaceId: shellCtx?.workspaceId || workspaceId,
              branchId: shellCtx?.branchId || initialBranchId,
              documentId: docId,
              sourceText,
              themePresetId,
              includeAgenda: Boolean(agendaEl.checked),
              includeSummary: Boolean(summaryEl.checked),
              generateNotes: Boolean(notesEl.checked),
              replaceExisting: Boolean(replaceEl.checked),
              author: 'human:studio'
            })
          });
          const payload = await res.json();
          if (!res.ok) {
            const errMsg = payload?.error || `HTTP ${res.status}`;
            statusEl.textContent = errMsg;
            shellCtx?.showToast(errMsg, 'error');
            return;
          }
          if (payload.track?.projection && pptViewer) {
            pptViewer.activeSlideNumber = 1;
            pptViewer.selectedShapeId = null;
            pptViewer.selectedMasterPalette = payload.result?.appliedThemeId || themePresetId;
            pptViewer.render(payload.track.projection);
          }
          const themeLabel = t(`ppt.theme.preset.${payload.result?.appliedThemeId || themePresetId}`);
          shellCtx?.showToast(t('ppt.outline.success', {
            title: payload.result?.deckTitle || docId,
            count: payload.result?.generatedSlideCount ?? payload.result?.slideCount ?? 0,
            theme: themeLabel
          }), 'success');
          shellCtx?.appendTrace('ppt.generate_from_outline', payload.result);
          closeModal();
          await fetchAndSyncServerAudit();
          await shellCtx?.refreshTimeline();
        } catch (err) {
          shellCtx?.showToast(err instanceof Error ? err.message : 'network', 'error');
        } finally {
          btnSubmit.disabled = false;
        }
      }
    }
  });

  outlineModal = el('div', {
    id: 'ppt-outline-modal',
    className: 'oas-modal-backdrop',
    role: 'dialog',
    'aria-modal': 'true',
    hidden: true,
    on: { click: (e) => { if (e.target === outlineModal) closeModal(); } }
  },
    el('div', { className: 'oas-modal-card ppt-outline-modal-card' },
      el('div', { className: 'oas-modal-header' },
        el('div', {},
          el('h2', { className: 'oas-modal-title', 'data-i18n': 'ppt.outline.modalTitle', text: t('ppt.outline.modalTitle') }),
          el('p', { className: 'oas-modal-sub', 'data-i18n': 'ppt.outline.modalSub', text: t('ppt.outline.modalSub') })
        ),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-icon',
          'data-i18n-title': 'common.close',
          title: t('common.close'),
          text: '✕',
          on: { click: closeModal }
        })
      ),
      el('div', { className: 'oas-form-stack ppt-outline-form' },
        el('div', { className: 'ppt-outline-row-head' },
          el('label', { className: 'oas-field-label', for: 'ppt-outline-source', 'data-i18n': 'ppt.outline.sourceLabel', text: t('ppt.outline.sourceLabel') }),
          (() => {
            const handoffFileInput = el('input', {
              type: 'file',
              accept: '.json,application/json',
              hidden: true,
              on: {
                change: async () => {
                  const file = handoffFileInput.files?.[0];
                  handoffFileInput.value = '';
                  if (!file) return;
                  try {
                    const raw = await file.text();
                    JSON.parse(raw);
                    sourceEl.value = raw;
                    sourceEl.focus();
                    shellCtx?.showToast(t('handoff.loadedToOutline', { name: file.name }), 'success');
                  } catch {
                    shellCtx?.showToast(t('handoff.invalidJson'), 'error');
                  }
                }
              }
            });
            return el('div', { className: 'oas-modal-footer-btns' },
              handoffFileInput,
              el('button', {
                id: 'btn-outline-import-handoff',
                type: 'button',
                className: 'oas-btn oas-btn-soft oas-btn-sm',
                'data-i18n': 'handoff.importBtn',
                'data-i18n-title': 'handoff.importTitle',
                text: t('handoff.importBtn'),
                title: t('handoff.importTitle'),
                on: { click: () => handoffFileInput.click() }
              }),
              el('button', {
                id: 'btn-outline-fill-sample',
                type: 'button',
                className: 'oas-btn oas-btn-soft oas-btn-sm',
                'data-i18n': 'ppt.outline.fillSample',
                text: t('ppt.outline.fillSample'),
                on: { click: () => { sourceEl.value = SAMPLE_OUTLINE_ZH; sourceEl.focus(); } }
              })
            );
          })()
        ),
        sourceEl,
        el('div', { className: 'ppt-outline-controls' },
          el('label', { className: 'oas-field-group ppt-outline-theme-group' },
            el('span', { className: 'oas-field-label', 'data-i18n': 'ppt.outline.themeLabel', text: t('ppt.outline.themeLabel') }),
            themeEl
          ),
          el('div', { className: 'ppt-outline-checks' },
            el('label', { className: 'ppt-outline-check' }, agendaEl, el('span', { 'data-i18n': 'ppt.outline.optAgenda', text: t('ppt.outline.optAgenda') })),
            el('label', { className: 'ppt-outline-check' }, summaryEl, el('span', { 'data-i18n': 'ppt.outline.optSummary', text: t('ppt.outline.optSummary') })),
            el('label', { className: 'ppt-outline-check' }, notesEl, el('span', { 'data-i18n': 'ppt.outline.optNotes', text: t('ppt.outline.optNotes') })),
            el('label', { className: 'ppt-outline-check' }, replaceEl, el('span', { 'data-i18n': 'ppt.outline.optReplace', text: t('ppt.outline.optReplace') }))
          )
        )
      ),
      el('div', { className: 'oas-modal-footer' },
        statusEl,
        el('div', { className: 'oas-modal-footer-btns' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'common.cancel',
            text: t('common.cancel'),
            on: { click: closeModal }
          }),
          btnSubmit
        )
      )
    )
  );
  outlineModal.openOutline = () => {
    statusEl.textContent = '';
    outlineModal.hidden = false;
    sourceEl.focus();
  };
  document.body.appendChild(outlineModal);
}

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
      const btnOutline = el('button', {
        id: 'btn-ppt-outline-open',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'ppt.outline.btn',
        'data-i18n-title': 'ppt.outline.btnTitle',
        title: t('ppt.outline.btnTitle'),
        text: t('ppt.outline.btn'),
        on: { click: () => outlineModal?.openOutline?.() }
      });
      const btnPresent = el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-primary',
        'data-i18n': 'ppt.present',
        'data-i18n-title': 'ppt.presentTitle',
        title: t('ppt.presentTitle'),
        text: t('ppt.present'),
        on: { click: () => pptViewer?.openPresentationMode() }
      });
      return { right: [btnOutline, btnPresent] };
    },

    async mount(container, ctx) {
      shellCtx = ctx;
      buildOutlineModal();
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

    unmount() {
      outlineModal?.remove();
      outlineModal = null;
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
