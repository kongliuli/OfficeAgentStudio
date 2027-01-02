// src/Studio.Host/wwwroot/word-app.js
// Standalone WordAgent 3-Column Workbench powered by Studio.Web.Core (zero Excel/PDF/PPT dependencies)

import { WordRevisionViewer } from './adapters/word-viewer.js?v=2.1.1';
import { setLocale as setLegacyLocale, t as tLegacy } from './i18n.js?v=2.1.1';
import {
  mountStudioShell,
  registerMessages,
  loadModelConfig,
  getLocale,
  t,
  el,
  clear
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
    'word.toolbar.template': '模板套打',
    'word.toolbar.templateTitle': '识别 {{field}} 占位符并执行单份填充或批量套打导出',
    'word.template.title': '模板占位符填充与批量套打',
    'word.template.sub': '自动识别文档中的 {{field}} 占位符，支持单份填充或批量生成 .zip / 合并 .docx',
    'word.template.tabSingle': '单份填充',
    'word.template.tabBatch': '批量套打',
    'word.template.refresh': '重新识别',
    'word.template.insertSample': '插入示例占位符',
    'word.template.detected': '已识别 {fields} 个占位符字段（共 {total} 处）',
    'word.template.empty': '当前文档未检测到 {{field}} 占位符。可点击「插入示例占位符」快速体验。',
    'word.template.fieldCount': '{count} 处',
    'word.template.applyDoc': '应用到当前文档',
    'word.template.downloadDocx': '导出填充 .docx',
    'word.template.batchHint': '每条记录为一个 JSON 对象（键名对应占位符字段），支持最多 200 条记录批量套打：',
    'word.template.addRecord': '+ 追加示例记录',
    'word.template.outputFormat': '导出格式',
    'word.template.formatZip': 'ZIP 压缩包（每条记录独立 .docx）',
    'word.template.formatMerged': '合并为单份 .docx（分页分隔）',
    'word.template.filePattern': '文件命名模板（可选）',
    'word.template.filePatternPh': '例如 {{client_name}}-合同',
    'word.template.batchExport': '批量套打导出',
    'word.template.applied': '已填充 {count} 处占位符并保存版本层',
    'word.template.exported': '已导出填充后的文档',
    'word.template.batchExported': '已完成 {count} 条记录批量套打导出',
    'word.template.sampleInserted': '已插入示例模板占位符',
    'word.template.invalidJson': '批量数据必须是有效的 JSON 对象数组（至少 1 条记录）',
    'word.template.needValues': '请至少填写一个占位符字段值',
    'word.template.failed': '模板填充失败',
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
    'word.toolbar.template': 'Template Fill',
    'word.toolbar.templateTitle': 'Detect {{field}} placeholders for single fill or batch mail-merge export',
    'word.template.title': 'Template Fill & Batch Mail-Merge',
    'word.template.sub': 'Auto-detect {{field}} placeholders for single-record fill or batch .zip / merged .docx export',
    'word.template.tabSingle': 'Single Fill',
    'word.template.tabBatch': 'Batch Mail-Merge',
    'word.template.refresh': 'Re-scan',
    'word.template.insertSample': 'Insert Sample Placeholders',
    'word.template.detected': 'Detected {fields} placeholder field(s) ({total} occurrence(s))',
    'word.template.empty': 'No {{field}} placeholders found. Click "Insert Sample Placeholders" to try it out.',
    'word.template.fieldCount': '{count}x',
    'word.template.applyDoc': 'Apply to Document',
    'word.template.downloadDocx': 'Export Filled .docx',
    'word.template.batchHint': 'Provide a JSON array of record objects (keys match placeholder names, up to 200 records):',
    'word.template.addRecord': '+ Add Sample Row',
    'word.template.outputFormat': 'Output Format',
    'word.template.formatZip': 'ZIP Archive (one .docx per record)',
    'word.template.formatMerged': 'Merged .docx (page-break separated)',
    'word.template.filePattern': 'Filename Pattern (optional)',
    'word.template.filePatternPh': 'e.g. {{client_name}}-contract',
    'word.template.batchExport': 'Batch Mail-Merge Export',
    'word.template.applied': 'Filled {count} placeholder(s) and saved version layer',
    'word.template.exported': 'Exported filled document',
    'word.template.batchExported': 'Exported batch mail-merge for {count} record(s)',
    'word.template.sampleInserted': 'Inserted sample template placeholders',
    'word.template.invalidJson': 'Batch data must be a valid non-empty JSON array of objects',
    'word.template.needValues': 'Please enter at least one placeholder value',
    'word.template.failed': 'Template fill failed',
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

let templateModal = null;
let tplTabSingleBtn = null;
let tplTabBatchBtn = null;
let tplPanelSingle = null;
let tplPanelBatch = null;
let tplDetectedSummary = null;
let tplFieldsHost = null;
let tplStatusSingle = null;
let tplBatchJson = null;
let tplBatchFormat = null;
let tplBatchPattern = null;
let tplStatusBatch = null;
let detectedPlaceholders = [];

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

  const closeTemplate = () => { templateModal.hidden = true; };
  const setTemplateTab = (tab) => {
    const isBatch = tab === 'batch';
    tplTabSingleBtn.classList.toggle('active', !isBatch);
    tplTabSingleBtn.setAttribute('aria-selected', !isBatch ? 'true' : 'false');
    tplTabBatchBtn.classList.toggle('active', isBatch);
    tplTabBatchBtn.setAttribute('aria-selected', isBatch ? 'true' : 'false');
    tplPanelSingle.hidden = isBatch;
    tplPanelBatch.hidden = !isBatch;
  };

  tplTabSingleBtn = el('button', {
    type: 'button',
    className: 'tpl-tab-btn active',
    role: 'tab',
    'aria-selected': 'true',
    'data-i18n': 'word.template.tabSingle',
    text: t('word.template.tabSingle'),
    on: { click: () => setTemplateTab('single') }
  });
  tplTabBatchBtn = el('button', {
    type: 'button',
    className: 'tpl-tab-btn',
    role: 'tab',
    'aria-selected': 'false',
    'data-i18n': 'word.template.tabBatch',
    text: t('word.template.tabBatch'),
    on: { click: () => setTemplateTab('batch') }
  });
  tplDetectedSummary = el('div', { className: 'tpl-summary-bar' });
  tplFieldsHost = el('div', { className: 'tpl-fields-host' });
  tplStatusSingle = el('span', { className: 'cfg-status' });
  tplBatchJson = el('textarea', { className: 'oas-field-input tpl-json-input', rows: 7 });
  tplBatchFormat = el('select', { className: 'oas-field-input' },
    el('option', { value: 'zip', 'data-i18n': 'word.template.formatZip', text: t('word.template.formatZip') }),
    el('option', { value: 'merged_docx', 'data-i18n': 'word.template.formatMerged', text: t('word.template.formatMerged') })
  );
  tplBatchPattern = el('input', {
    type: 'text',
    className: 'oas-field-input',
    'data-i18n-placeholder': 'word.template.filePatternPh',
    placeholder: t('word.template.filePatternPh')
  });
  tplStatusBatch = el('span', { className: 'cfg-status' });

  const buildSampleRecord = (keys, idx) => {
    const rec = {};
    (keys.length > 0 ? keys : ['client_name', 'contract_date', 'amount']).forEach((k) => {
      if (/date|日期/i.test(k)) rec[k] = `2026-0${Math.min(idx, 9)}-15`;
      else if (/amount|price|金额|total/i.test(k)) rec[k] = `${(idx * 12500).toLocaleString('en-US')}`;
      else rec[k] = `${k}_${idx}`;
    });
    return rec;
  };

  const renderPlaceholderForm = (result) => {
    detectedPlaceholders = result?.placeholders ?? [];
    const total = result?.totalOccurrences ?? 0;
    tplDetectedSummary.textContent = detectedPlaceholders.length > 0
      ? t('word.template.detected', { fields: detectedPlaceholders.length, total })
      : t('word.template.empty');
    clear(tplFieldsHost);
    if (detectedPlaceholders.length === 0) {
      tplFieldsHost.appendChild(el('div', { className: 'word-muted', text: t('word.template.empty') }));
    } else {
      for (const ph of detectedPlaceholders) {
        tplFieldsHost.appendChild(
          el('label', { className: 'tpl-field-row' },
            el('div', { className: 'tpl-field-meta' },
              el('span', { className: 'tpl-field-key', text: `{{${ph.key}}}` }),
              el('span', { className: 'tpl-field-count', text: t('word.template.fieldCount', { count: ph.count }) })
            ),
            el('input', { type: 'text', className: 'oas-field-input', dataset: { tplKey: ph.key }, placeholder: ph.key })
          )
        );
      }
    }
    const keys = detectedPlaceholders.map((p) => p.key);
    tplBatchJson.value = JSON.stringify([buildSampleRecord(keys, 1), buildSampleRecord(keys, 2)], null, 2);
  };

  const scanPlaceholders = async () => {
    tplStatusSingle.textContent = '';
    tplStatusBatch.textContent = '';
    const docId = shellCtx?.documentId || initialDocId;
    const res = await fetch(`/api/word/template/placeholders?documentId=${encodeURIComponent(docId)}`);
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      shellCtx?.showToast(err.error || t('word.template.failed'), 'error');
      return;
    }
    renderPlaceholderForm(await res.json());
  };

  const collectSingleValues = () => {
    const values = {};
    tplFieldsHost.querySelectorAll('input[data-tpl-key]').forEach((input) => {
      const key = input.dataset.tplKey;
      if (key && input.value !== '') values[key] = input.value;
    });
    return values;
  };

  const triggerBlobDownload = (blob, filename) => {
    const url = URL.createObjectURL(blob);
    const a = el('a', { href: url, download: filename });
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
  };

  const submitSingleFill = async (applyToDocument, download) => {
    const values = collectSingleValues();
    if (Object.keys(values).length === 0) {
      tplStatusSingle.textContent = t('word.template.needValues');
      return;
    }
    const docId = shellCtx?.documentId || initialDocId;
    const res = await fetch('/api/word/template/fill', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: shellCtx?.workspaceId || workspaceId,
        branchId: shellCtx?.branchId || initialBranchId,
        documentId: docId,
        values,
        applyToDocument,
        download,
        author: 'human:studio'
      })
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      shellCtx?.showToast(err.error || t('word.template.failed'), 'error');
      return;
    }
    if (download) {
      triggerBlobDownload(await res.blob(), `${docId}-filled.docx`);
      const msg = t('word.template.exported');
      tplStatusSingle.textContent = msg;
      shellCtx?.showToast(msg, 'success');
      return;
    }
    const payload = await res.json();
    if (payload.track?.projection) wordViewer?.render(payload.track.projection);
    else await wordViewer?.load();
    await shellCtx?.refreshTimeline();
    await scanPlaceholders();
    const msg = t('word.template.applied', { count: payload.result?.replacedCount ?? 0 });
    tplStatusSingle.textContent = msg;
    shellCtx?.showToast(msg, 'success');
  };

  tplPanelSingle = el('div', { className: 'tpl-panel active' },
    tplFieldsHost,
    el('div', { className: 'oas-modal-footer' },
      tplStatusSingle,
      el('div', { className: 'oas-modal-footer-btns' },
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft',
          'data-i18n': 'word.template.downloadDocx',
          text: t('word.template.downloadDocx'),
          on: { click: () => void submitSingleFill(false, true) }
        }),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-primary',
          'data-i18n': 'word.template.applyDoc',
          text: t('word.template.applyDoc'),
          on: { click: () => void submitSingleFill(true, false) }
        })
      )
    )
  );

  tplPanelBatch = el('div', { className: 'tpl-panel active', hidden: true },
    el('div', { className: 'oas-form-stack' },
      el('div', { className: 'tpl-batch-head' },
        el('span', { className: 'oas-field-label', 'data-i18n': 'word.template.batchHint', text: t('word.template.batchHint') }),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-soft',
          'data-i18n': 'word.template.addRecord',
          text: t('word.template.addRecord'),
          on: {
            click: () => {
              let arr = [];
              try {
                const parsed = JSON.parse(tplBatchJson.value || '[]');
                if (Array.isArray(parsed)) arr = parsed;
              } catch { arr = []; }
              arr.push(buildSampleRecord(detectedPlaceholders.map((p) => p.key), arr.length + 1));
              tplBatchJson.value = JSON.stringify(arr, null, 2);
            }
          }
        })
      ),
      tplBatchJson,
      el('div', { className: 'ps-row' },
        el('label', { className: 'oas-field-group ps-flex-1' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.template.outputFormat', text: t('word.template.outputFormat') }),
          tplBatchFormat
        ),
        el('label', { className: 'oas-field-group ps-flex-1' },
          el('span', { className: 'oas-field-label', 'data-i18n': 'word.template.filePattern', text: t('word.template.filePattern') }),
          tplBatchPattern
        )
      )
    ),
    el('div', { className: 'oas-modal-footer' },
      tplStatusBatch,
      el('div', { className: 'oas-modal-footer-btns' },
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-primary',
          'data-i18n': 'word.template.batchExport',
          text: t('word.template.batchExport'),
          on: {
            click: async () => {
              let records = null;
              try {
                const parsed = JSON.parse(tplBatchJson.value || '[]');
                if (Array.isArray(parsed) && parsed.length > 0 && parsed.every((r) => r && typeof r === 'object' && !Array.isArray(r))) {
                  records = parsed;
                }
              } catch { records = null; }
              if (!records) {
                tplStatusBatch.textContent = t('word.template.invalidJson');
                shellCtx?.showToast(t('word.template.invalidJson'), 'error');
                return;
              }
              const docId = shellCtx?.documentId || initialDocId;
              const outputFormat = tplBatchFormat.value || 'zip';
              const res = await fetch('/api/word/template/mail-merge', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                  documentId: docId,
                  records,
                  outputFormat,
                  fileNamePattern: tplBatchPattern.value.trim() || null
                })
              });
              if (!res.ok) {
                const err = await res.json().catch(() => ({}));
                shellCtx?.showToast(err.error || t('word.template.failed'), 'error');
                return;
              }
              const ext = outputFormat === 'merged_docx' ? 'merged.docx' : 'mailmerge.zip';
              triggerBlobDownload(await res.blob(), `${docId}-${ext}`);
              const msg = t('word.template.batchExported', { count: records.length });
              tplStatusBatch.textContent = msg;
              shellCtx?.showToast(msg, 'success');
            }
          }
        })
      )
    )
  );

  templateModal = el('div', {
    id: 'template-fill-modal',
    className: 'oas-modal-backdrop',
    role: 'dialog',
    'aria-modal': 'true',
    hidden: true,
    on: { click: (ev) => { if (ev.target === templateModal) closeTemplate(); } }
  },
    el('div', { className: 'oas-modal-card tpl-modal-card' },
      el('div', { className: 'oas-modal-header' },
        el('div', {},
          el('h2', { className: 'oas-modal-title', 'data-i18n': 'word.template.title', text: t('word.template.title') }),
          el('p', { className: 'oas-modal-sub', 'data-i18n': 'word.template.sub', text: t('word.template.sub') })
        ),
        el('button', {
          type: 'button',
          className: 'oas-btn oas-btn-icon',
          'data-i18n-title': 'common.close',
          title: t('common.close'),
          text: '✕',
          on: { click: closeTemplate }
        })
      ),
      el('div', { className: 'tpl-toolbar' },
        el('div', { className: 'tpl-tabs', role: 'tablist' }, tplTabSingleBtn, tplTabBatchBtn),
        el('div', { className: 'tpl-toolbar-actions' },
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'word.template.insertSample',
            text: t('word.template.insertSample'),
            on: {
              click: async () => {
                const res = await fetch('/api/word/insert-structure', {
                  method: 'POST',
                  headers: { 'Content-Type': 'application/json' },
                  body: JSON.stringify({
                    workspaceId: shellCtx?.workspaceId || workspaceId,
                    branchId: shellCtx?.branchId || initialBranchId,
                    documentId: shellCtx?.documentId || initialDocId,
                    kind: 'paragraph',
                    text: 'Client: {{client_name}} | Date: {{contract_date}} | Total Amount: {{amount}}',
                    author: 'human:studio',
                    commitMessage: 'Insert sample template placeholders'
                  })
                });
                const payload = await res.json();
                if (!res.ok) {
                  shellCtx?.showToast(payload.error || t('word.template.failed'), 'error');
                  return;
                }
                if (payload.track?.projection) wordViewer?.render(payload.track.projection);
                else await wordViewer?.load();
                await shellCtx?.refreshTimeline();
                await scanPlaceholders();
                shellCtx?.showToast(t('word.template.sampleInserted'), 'success');
              }
            }
          }),
          el('button', {
            type: 'button',
            className: 'oas-btn oas-btn-soft',
            'data-i18n': 'word.template.refresh',
            text: t('word.template.refresh'),
            on: { click: () => void scanPlaceholders() }
          })
        )
      ),
      tplDetectedSummary,
      tplPanelSingle,
      tplPanelBatch
    )
  );
  templateModal.openTemplateFill = async () => {
    setTemplateTab('single');
    templateModal.hidden = false;
    await scanPlaceholders();
  };
  document.body.appendChild(templateModal);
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

      const btnTemplate = el('button', {
        id: 'btn-word-template',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'word.toolbar.template',
        'data-i18n-title': 'word.toolbar.templateTitle',
        text: t('word.toolbar.template'),
        title: t('word.toolbar.templateTitle'),
        on: { click: () => void templateModal?.openTemplateFill?.() }
      });

      const btnHandoffExport = el('button', {
        id: 'btn-word-handoff-export',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'handoff.exportBtn',
        'data-i18n-title': 'handoff.exportTitle',
        text: t('handoff.exportBtn'),
        title: t('handoff.exportTitle'),
        on: {
          click: async () => {
            try {
              const docId = shellCtx?.documentId || initialDocId;
              const data = await shellCtx?.apiClient?.exportHandoff('word', {
                documentId: docId,
                workspaceId: shellCtx?.workspaceId || workspaceId,
                branchId: shellCtx?.branchId || initialBranchId
              });
              const artifact = data?.artifact ?? data;
              const blob = new Blob([JSON.stringify(artifact, null, 2)], { type: 'application/json' });
              const url = URL.createObjectURL(blob);
              const a = el('a', { href: url, download: `${docId}.handoff.json` });
              a.click();
              URL.revokeObjectURL(url);
              shellCtx?.showToast(t('handoff.exportSuccess', { name: docId }), 'success');
              shellCtx?.appendTrace('word.handoff.export', { documentId: docId, schemaVersion: artifact?.schemaVersion });
            } catch (err) {
              shellCtx?.showToast(err instanceof Error ? err.message : t('handoff.exportFailed'), 'error');
            }
          }
        }
      });

      const handoffImportInput = el('input', {
        type: 'file',
        accept: '.json,application/json',
        hidden: true,
        on: {
          change: async () => {
            const file = handoffImportInput.files?.[0];
            handoffImportInput.value = '';
            if (!file) return;
            try {
              const text = await file.text();
              const parsed = JSON.parse(text);
              const artifact = parsed?.artifact ?? parsed;
              const docId = shellCtx?.documentId || initialDocId;
              const res = await shellCtx?.apiClient?.importHandoff('word', {
                workspaceId: shellCtx?.workspaceId || workspaceId,
                branchId: shellCtx?.branchId || initialBranchId,
                documentId: docId,
                handoff: artifact,
                author: 'human:studio'
              });
              if (res?.projection && wordViewer) {
                wordViewer.render(res.projection);
              }
              shellCtx?.showToast(t('handoff.importSuccess', { title: artifact?.title || docId }), 'success');
              shellCtx?.appendTrace('word.handoff.import', { documentId: docId, inserted: res?.insertedCount });
              await shellCtx?.refreshTimeline();
            } catch (err) {
              shellCtx?.showToast(err instanceof Error ? err.message : t('handoff.importFailed'), 'error');
            }
          }
        }
      });

      const btnHandoffImport = el('button', {
        id: 'btn-word-handoff-import',
        type: 'button',
        className: 'oas-btn oas-btn-soft',
        'data-i18n': 'handoff.importBtn',
        'data-i18n-title': 'handoff.importTitle',
        text: t('handoff.importBtn'),
        title: t('handoff.importTitle'),
        on: { click: () => handoffImportInput.click() }
      });

      return {
        left: [btnToggleOutline],
        center: [modeGroup],
        right: [btnTemplate, btnHandoffExport, btnHandoffImport, handoffImportInput, btnMarkdown]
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
        getModelConfig: () => loadModelConfig(),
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
      templateModal?.remove();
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
