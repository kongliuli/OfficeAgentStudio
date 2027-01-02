// src/Studio.Host/wwwroot/word-app.js
// Standalone WordAgent 3-Column Workbench powered by Studio.Web.Core (zero Excel/PDF/PPT dependencies)

import { WordRevisionViewer } from './adapters/word-viewer.js?v=2.1.1';
import { setLocale as setLegacyLocale, t as tLegacy } from './i18n.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  getLocale,
  t,
  el
} from './web-core/index.js?v=2.1.1';

registerMessages({
  'zh-CN': {
    'word.outline.collapse': '收起大纲',
    'word.outline.expand': '大纲',
    'word.outline.toggleTitle': '折叠或展开左侧文档大纲',
    'word.outline.title': '文档大纲',
    'word.toolbar.mode.revisions': '修订模式',
    'word.toolbar.mode.final': '最终状态',
    'word.toolbar.mode.original': '原始状态',
    'word.toolbar.markdown': 'Markdown',
    'word.proposeEdit.title': '原生修订改写（Track Changes）',
    'word.proposeEdit.find': '查找原文（留空则在段尾追加）',
    'word.proposeEdit.replace': '替换为（留空则删除原文）',
    'word.proposeEdit.submit': '提交修订',
    'word.pageSetup.title': '页眉、页脚与页面设置',
    'word.pageSetup.header': '页眉文字',
    'word.pageSetup.footer': '页脚文字',
    'word.pageSetup.pageSize': '纸张尺寸',
    'word.pageSetup.orientation': '方向',
    'word.pageSetup.portrait': '纵向',
    'word.pageSetup.landscape': '横向',
    'word.pageSetup.includePageNum': '显示页码',
    'word.pageSetup.apply': '应用设置',
    'word.pageSetup.done': '页面设置已更新',
    'word.updatedPointer': '文档内容已更新'
  },
  'en-US': {
    'word.outline.collapse': 'Hide Outline',
    'word.outline.expand': 'Outline',
    'word.outline.toggleTitle': 'Collapse or expand document outline',
    'word.outline.title': 'Outline',
    'word.toolbar.mode.revisions': 'Revisions',
    'word.toolbar.mode.final': 'Final',
    'word.toolbar.mode.original': 'Original',
    'word.toolbar.markdown': 'Markdown',
    'word.proposeEdit.title': 'Propose Tracked Edit',
    'word.proposeEdit.find': 'Find text (leave blank to append)',
    'word.proposeEdit.replace': 'Replace with (leave blank to delete)',
    'word.proposeEdit.submit': 'Propose Revision',
    'word.pageSetup.title': 'Header, Footer & Page Setup',
    'word.pageSetup.header': 'Header Text',
    'word.pageSetup.footer': 'Footer Text',
    'word.pageSetup.pageSize': 'Page Size',
    'word.pageSetup.orientation': 'Orientation',
    'word.pageSetup.portrait': 'Portrait',
    'word.pageSetup.landscape': 'Landscape',
    'word.pageSetup.includePageNum': 'Include page number',
    'word.pageSetup.apply': 'Apply Setup',
    'word.pageSetup.done': 'Document page setup updated',
    'word.updatedPointer': 'Document updated'
  }
});

setLegacyLocale(getLocale());

const params = new URLSearchParams(location.search);
const workspaceId = params.get('workspace') || 'word-main';
const initialDocId = params.get('doc') || 'report-q4-01';
const initialBranchId = params.get('branch') || 'main';

let wordViewer = null;
let shellCtx = null;
let stageSplitEl = null;
let btnToggleOutline = null;
let outlineToggleLabel = null;
let viewModeButtons = [];
let pendingProposeBlockId = '';
let pendingMediaAnchorBlockId = null;
let wordMediaInput = null;

// Modals built cleanly with Studio.Web.Core classes (zero inline styles)
let proposeModal = null;
let proposeBlockLabel = null;
let proposeFindInput = null;
let proposeReplaceInput = null;

let pageSetupModal = null;
let psHeaderInput = null;
let psFooterInput = null;
let psSizeSelect = null;
let psOrientSelect = null;
let psPageNumCheck = null;

function updateOutlineToggleUi() {
  if (!stageSplitEl) return;
  const collapsed = stageSplitEl.classList.contains('outline-collapsed');
  if (outlineToggleLabel) {
    outlineToggleLabel.textContent = collapsed ? t('word.outline.expand') : t('word.outline.collapse');
  }
  btnToggleOutline?.classList.toggle('is-active', !collapsed);
}

function buildWordModals() {
  proposeBlockLabel = el('p', { className: 'oas-modal-sub' });
  proposeFindInput = el('textarea', { className: 'oas-field-input', rows: 2 });
  proposeReplaceInput = el('textarea', { className: 'oas-field-input', rows: 3 });

  const closePropose = () => {
    proposeModal.hidden = true;
    pendingProposeBlockId = '';
  };

  proposeModal = el('div', {
    className: 'oas-modal-backdrop',
    role: 'dialog',
    'aria-modal': 'true',
    hidden: true,
    on: { click: (ev) => { if (ev.target === proposeModal) closePropose(); } }
  },
    el('div', { className: 'oas-modal-card' },
      el('div', { className: 'oas-modal-header' },
        el('div', {},
          el('h2', { className: 'oas-modal-title', 'data-i18n': 'word.proposeEdit.title', text: t('word.proposeEdit.title') }),
          proposeBlockLabel
        ),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-icon',
          'data-i18n-title': 'common.close',
          title: t('common.close'),
          text: '✕',
          on: { click: closePropose }
        })
      ),
      el('div', { className: 'oas-form-stack' },
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.proposeEdit.find', text: t('word.proposeEdit.find') }),
          proposeFindInput
        ),
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.proposeEdit.replace', text: t('word.proposeEdit.replace') }),
          proposeReplaceInput
        )
      ),
      el('div', { className: 'oas-modal-footer' },
        el('span'),
        el('div', { className: 'oas-modal-footer-btns' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'common.cancel',
            text: t('common.cancel'),
            on: { click: closePropose }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-primary',
            'data-i18n': 'word.proposeEdit.submit',
            text: t('word.proposeEdit.submit'),
            on: {
              click: async () => {
                if (!pendingProposeBlockId || !wordViewer) return;
                const ok = await wordViewer.proposeEdit({
                  blockId: pendingProposeBlockId,
                  findText: proposeFindInput.value,
                  replaceText: proposeReplaceInput.value
                });
                if (ok) closePropose();
              }
            }
          })
        )
      )
    )
  );

  psHeaderInput = el('input', { className: 'oas-field-input', type: 'text' });
  psFooterInput = el('input', { className: 'oas-field-input', type: 'text' });
  psSizeSelect = el('select', { className: 'oas-field-input' },
    el('option', { value: 'A4', text: 'A4' }),
    el('option', { value: 'Letter', text: 'Letter' }),
    el('option', { value: 'Legal', text: 'Legal' })
  );
  psOrientSelect = el('select', { className: 'oas-field-input' },
    el('option', { value: 'portrait', 'data-i18n': 'word.pageSetup.portrait', text: t('word.pageSetup.portrait') }),
    el('option', { value: 'landscape', 'data-i18n': 'word.pageSetup.landscape', text: t('word.pageSetup.landscape') })
  );
  psPageNumCheck = el('input', { type: 'checkbox' });

  const closePageSetup = () => {
    pageSetupModal.hidden = true;
  };

  pageSetupModal = el('div', {
    className: 'oas-modal-backdrop',
    role: 'dialog',
    'aria-modal': 'true',
    hidden: true,
    on: { click: (ev) => { if (ev.target === pageSetupModal) closePageSetup(); } }
  },
    el('div', { className: 'oas-modal-card' },
      el('div', { className: 'oas-modal-header' },
        el('h2', { className: 'oas-modal-title', 'data-i18n': 'word.pageSetup.title', text: t('word.pageSetup.title') }),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-icon',
          'data-i18n-title': 'common.close',
          title: t('common.close'),
          text: '✕',
          on: { click: closePageSetup }
        })
      ),
      el('div', { className: 'oas-form-stack' },
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.pageSetup.header', text: t('word.pageSetup.header') }),
          psHeaderInput
        ),
        el('label', { className: 'oas-field-group' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.pageSetup.footer', text: t('word.pageSetup.footer') }),
          psFooterInput
        ),
        el('div', { className: 'ps-row' },
          el('label', { className: 'oas-field-group ps-flex-1' },
            el('span', { className: 'oas-field-label', 'data-i18n': 'word.pageSetup.pageSize', text: t('word.pageSetup.pageSize') }),
            psSizeSelect
          ),
          el('label', { className: 'oas-field-group ps-flex-1' },
            el('span', { className: 'oas-field-label', 'data-i18n': 'word.pageSetup.orientation', text: t('word.pageSetup.orientation') }),
            psOrientSelect
          )
        ),
        el('label', { className: 'ps-checkbox' },
          psPageNumCheck,
          el('span', { 'data-i18n': 'word.pageSetup.includePageNum', text: t('word.pageSetup.includePageNum') })
        )
      ),
      el('div', { className: 'oas-modal-footer' },
        el('span'),
        el('div', { className: 'oas-modal-footer-btns' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'common.cancel',
            text: t('common.cancel'),
            on: { click: closePageSetup }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-primary',
            'data-i18n': 'word.pageSetup.apply',
            text: t('word.pageSetup.apply'),
            on: {
              click: async () => {
                if (!wordViewer) return;
                const ok1 = await wordViewer.manageSections({
                  action: 'set_header_footer',
                  headerText: psHeaderInput.value.trim(),
                  footerText: psFooterInput.value.trim(),
                  includePageNumber: Boolean(psPageNumCheck.checked)
                });
                const ok2 = await wordViewer.manageSections({
                  action: 'set_page_setup',
                  pageSize: psSizeSelect.value,
                  orientation: psOrientSelect.value
                });
                if (ok1 || ok2) {
                  shellCtx?.showToast(t('word.pageSetup.done'), 'success');
                  closePageSetup();
                }
              }
            }
          })
        )
      )
    )
  );

  document.body.appendChild(proposeModal);
  document.body.appendChild(pageSetupModal);
}

function openProposeEditModal(block) {
  pendingProposeBlockId = block.blockId;
  proposeBlockLabel.textContent = block.blockId;
  proposeFindInput.value = block.plainText || '';
  proposeReplaceInput.value = block.plainText || '';
  proposeModal.hidden = false;
  proposeReplaceInput.focus();
}

function openPageSetupModal(projection) {
  const hf = projection?.headerFooter ?? {};
  const ps = projection?.pageSetup ?? {};
  psHeaderInput.value = hf.headerText || '';
  psFooterInput.value = hf.footerText || '';
  psSizeSelect.value = ps.pageSize || 'A4';
  psOrientSelect.value = ps.orientation || 'portrait';
  psPageNumCheck.checked = Boolean(hf.hasPageNumber);
  pageSetupModal.hidden = false;
}

mountStudioShell({
  container: document.getElementById('studio-root'),
  workspaceId,
  documentId: initialDocId,
  branchId: initialBranchId,
  adapter: {
    kind: 'word',
    defaultDocId: 'report-q4-01',
    extraTabs: [
      { id: 'review', icon: '✓', labelKey: 'panel.tab.review', hasCount: true, insertAt: 1 }
    ],

    renderTopbarExtras() {
      outlineToggleLabel = el('span', { text: t('word.outline.collapse') });
      btnToggleOutline = el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-soft is-active',
        'data-i18n-title': 'word.outline.toggleTitle',
        title: t('word.outline.toggleTitle'),
        on: {
          click: () => {
            stageSplitEl?.classList.toggle('outline-collapsed');
            updateOutlineToggleUi();
          }
        }
      }, el('span', { 'aria-hidden': 'true', text: '☰' }), outlineToggleLabel);

      const modes = [
        { id: 'revisions', key: 'word.toolbar.mode.revisions' },
        { id: 'final', key: 'word.toolbar.mode.final' },
        { id: 'original', key: 'word.toolbar.mode.original' }
      ];
      viewModeButtons = modes.map((m, idx) => el('button', {
        type: 'button',
        className: `word-mode-btn${idx === 0 ? ' active' : ''}`,
        dataset: { wordMode: m.id },
        'data-i18n': m.key,
        text: t(m.key),
        on: { click: () => wordViewer?.setViewMode(m.id) }
      }));
      const modeGroup = el('div', { className: 'word-mode-segmented', role: 'group' }, ...viewModeButtons);

      const btnMarkdown = el('button', {
        type: 'button',
        className: 'oas-btn',
        'data-i18n': 'word.toolbar.markdown',
        text: t('word.toolbar.markdown'),
        on: { click: () => wordViewer?.openMarkdownPreview() }
      });

      return {
        left: [btnToggleOutline],
        center: [modeGroup],
        right: [btnMarkdown]
      };
    },

    async mount(container, ctx) {
      shellCtx = ctx;
      buildWordModals();

      wordMediaInput = el('input', {
        type: 'file',
        accept: 'image/*',
        hidden: true,
        on: {
          change: async () => {
            const file = wordMediaInput.files?.[0];
            wordMediaInput.value = '';
            if (!file || !wordViewer) return;
            const reader = new FileReader();
            reader.onload = async () => {
              const dataUrl = String(reader.result || '');
              const commaIdx = dataUrl.indexOf(',');
              const base64Data = commaIdx >= 0 ? dataUrl.slice(commaIdx + 1) : dataUrl;
              await wordViewer.insertMedia({
                base64Data,
                contentType: file.type || 'image/png',
                anchorBlockId: pendingMediaAnchorBlockId,
                position: 'after',
                widthIn: 4.5,
                altText: file.name
              });
            };
            reader.readAsDataURL(file);
          }
        }
      });

      const outlineStats = el('span', { className: 'word-outline-stats' });
      const outlineHost = el('div', { className: 'word-outline-host' });
      const outlinePane = el('aside', { className: 'word-outline-pane', 'aria-label': 'Document Outline' },
        el('div', { className: 'word-outline-head' },
          el('strong', { 'data-i18n': 'word.outline.title', text: t('word.outline.title') }),
          outlineStats
        ),
        outlineHost
      );

      const paperHost = el('div', { className: 'word-paper-host' });
      stageSplitEl = el('div', { className: 'word-stage-split' }, outlinePane, paperHost, wordMediaInput);
      container.appendChild(stageSplitEl);

      const reviewHost = el('div', { className: 'word-review-host' });
      ctx.getPanelContainer('review')?.appendChild(reviewHost);

      wordViewer = new WordRevisionViewer({
        outlineContainer: outlineHost,
        paperContainer: paperHost,
        reviewContainer: reviewHost,
        statsContainer: outlineStats,
        workspaceId: ctx.workspaceId,
        branchId: ctx.branchId,
        documentId: ctx.documentId,
        onTrace: (tag, detail) => ctx.appendTrace(tag, detail),
        onMutated: () => ctx.refreshTimeline(),
        onStateChange: ({ viewMode, revisionsCount, commentsCount }) => {
          viewModeButtons.forEach((btn) => {
            btn.classList.toggle('active', btn.dataset.wordMode === viewMode);
          });
          ctx.setTabCount('review', (revisionsCount || 0) + (commentsCount || 0));
        },
        onRequestProposeEdit: (block) => openProposeEditModal(block),
        onRequestPageSetup: (proj) => openPageSetupModal(proj),
        onRequestInsertMedia: (blockId) => {
          pendingMediaAnchorBlockId = blockId;
          wordMediaInput?.click();
        },
        onToast: (msg, isErr) => ctx.showToast(msg, isErr ? 'error' : 'success')
      });

      await wordViewer.load();
      const graph = await ctx.refreshTimeline();
      if ((!graph || !graph.commits || graph.commits.length === 0) && wordViewer.projection) {
        await ctx.saveCheckpoint('Initial document checkpoint', true);
      }
    },

    unmount() {
      proposeModal?.remove();
      pageSetupModal?.remove();
    },

    async loadDocument(docId, branchId) {
      if (!wordViewer) return;
      wordViewer.setDocument(docId);
      wordViewer.setBranch(branchId);
      await wordViewer.load();
    },

    getSnapshot() {
      return wordViewer?.projection ? JSON.stringify(wordViewer.projection) : null;
    },

    jumpToAnchor(anchor) {
      if (anchor && wordViewer) wordViewer.jumpToBlock(anchor);
    },

    exportDocument(docId) {
      window.open(`/api/word/export?documentId=${encodeURIComponent(docId)}`, '_blank', 'noopener');
    },

    async onAfterChatTurn() {
      if (wordViewer) await wordViewer.load();
    },

    onLocaleChange(locale) {
      setLegacyLocale(locale);
      updateOutlineToggleUi();
      if (wordViewer?.projection) wordViewer.render(wordViewer.projection);
    },

    async onRealtimeMessage(msg) {
      const method = msg?.method || msg?.type;
      const data = msg?.params ?? msg?.payload ?? {};
      if (method === 'word_render_projection' && wordViewer) {
        if (!data?.documentId || data.documentId === shellCtx?.documentId) {
          if (data?.projection) wordViewer.render(data.projection);
          else await wordViewer.load();
          shellCtx?.animateLivePointer({ visible: true, phase: 'executing', label: tLegacy('word.updatedPointer') });
          setTimeout(() => shellCtx?.animateLivePointer({ visible: false }), 1200);
          await shellCtx?.refreshTimeline();
        }
      }
    }
  }
});
