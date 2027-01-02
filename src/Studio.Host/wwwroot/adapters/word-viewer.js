// src/Studio.Host/wwwroot/adapters/word-viewer.js
import { t } from '../i18n.js?v=2.1.1';

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function safeHexColor(val) {
  const s = String(val ?? '').trim();
  return /^#[0-9a-fA-F]{6}$/.test(s) ? s : '';
}

function safeHttpUrl(val) {
  const s = String(val ?? '').trim();
  if (/^https?:\/\//i.test(s)) return s;
  return '';
}

function buildInlineStyle(seg) {
  const rules = [];
  const color = safeHexColor(seg.colorHex);
  if (color) rules.push(`color:${color}`);
  if (typeof seg.fontSizePt === 'number' && Number.isFinite(seg.fontSizePt) && seg.fontSizePt >= 6 && seg.fontSizePt <= 72) {
    rules.push(`font-size:${seg.fontSizePt}pt`);
  }
  return rules.length > 0 ? ` style="${rules.join(';')}"` : '';
}

function renderSegment(seg, viewMode) {
  if (viewMode === 'final' && seg.kind === 'del') return '';
  if (viewMode === 'original' && seg.kind === 'ins') return '';

  const safe = escapeHtml(seg.text);
  let inner = safe;
  if (seg.bold) inner = `<strong>${inner}</strong>`;
  if (seg.italic) inner = `<em>${inner}</em>`;
  if (seg.underline) inner = `<u>${inner}</u>`;
  if (seg.strike) inner = `<s>${inner}</s>`;

  const styleAttr = buildInlineStyle(seg);

  if (viewMode === 'revisions') {
    if (seg.kind === 'del') {
      const title = escapeHtml(`${t('word.review.del')} #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<del class="rev-del" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}"${styleAttr}>${inner}</del>`;
    }
    if (seg.kind === 'ins') {
      const title = escapeHtml(`${t('word.review.ins')} #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<ins class="rev-ins" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}"${styleAttr}>${inner}</ins>`;
    }
  }

  const href = safeHttpUrl(seg.linkUrl);
  if (href) {
    return `<a class="word-link" href="${escapeHtml(href)}" target="_blank" rel="noopener noreferrer"${styleAttr}>${inner}</a>`;
  }

  return `<span${styleAttr}>${inner}</span>`;
}

function parseTableCellId(blockId) {
  const m = /^tbl_(\d+)_r(\d+)_c(\d+)(?:_p(\d+))?$/i.exec(String(blockId ?? ''));
  if (!m) return null;
  return { tableKey: `tbl_${m[1]}`, row: Number(m[2]), col: Number(m[3]), para: m[4] ? Number(m[4]) : 1 };
}

function renderBlocksWithTables(blocks, viewMode, selectedBlockId) {
  const htmlParts = [];
  let i = 0;
  let decimalCounter = 0;
  let tableCount = 0;
  let firstTableId = '';

  while (i < blocks.length) {
    const block = blocks[i];
    const parsed = block.kind === 'table_cell' ? parseTableCellId(block.blockId) : null;

    if (parsed) {
      decimalCounter = 0;
      tableCount += 1;
      const tableKey = parsed.tableKey;
      if (!firstTableId) firstTableId = tableKey;
      const rowsMap = new Map();
      let maxCol = 1;

      while (i < blocks.length) {
        const cur = blocks[i];
        const info = cur.kind === 'table_cell' ? parseTableCellId(cur.blockId) : null;
        if (!info || info.tableKey !== tableKey) break;
        if (!rowsMap.has(info.row)) rowsMap.set(info.row, new Map());
        const rowMap = rowsMap.get(info.row);
        if (!rowMap.has(info.col)) rowMap.set(info.col, []);
        rowMap.get(info.col).push(cur);
        if (info.col > maxCol) maxCol = info.col;
        i++;
      }

      const sortedRows = [...rowsMap.keys()].sort((a, b) => a - b);
      const rowsHtml = sortedRows.map((rNum) => {
        const colMap = rowsMap.get(rNum);
        const cells = [];
        for (let c = 1; c <= maxCol; c++) {
          const cellBlocks = colMap.get(c);
          if (!cellBlocks || cellBlocks.length === 0) {
            cells.push('<td></td>');
          } else {
            const firstId = cellBlocks[0].blockId;
            const selectedCls = firstId === selectedBlockId ? ' is-selected' : '';
            const inner = cellBlocks
              .map((cb) => (cb.segments ?? []).map((s) => renderSegment(s, viewMode)).join('') || '&nbsp;')
              .join('<br/>');
            cells.push(
              `<td class="${selectedCls.trim()}" data-block-id="${escapeHtml(firstId)}" data-table-id="${escapeHtml(tableKey)}"><span class="word-cell-tag">${escapeHtml(firstId)}</span>${inner}</td>`
            );
          }
        }
        return `<tr>${cells.join('')}</tr>`;
      }).join('');

      htmlParts.push(`<div class="word-table-wrap" data-table-id="${escapeHtml(tableKey)}"><table class="word-table">${rowsHtml}</table></div>`);
      continue;
    }

    const segmentsHtml = (block.segments ?? []).map((s) => renderSegment(s, viewMode)).join('');
    const tag = block.headingLevel ? `h${Math.min(Math.max(block.headingLevel, 1), 6)}` : 'p';
    const alignClass = block.alignment && ['center', 'right', 'justify'].includes(block.alignment)
      ? ` align-${block.alignment}`
      : '';
    const shading = safeHexColor(block.shadingHex);
    const blockStyle = shading ? ` style="background:${shading}"` : '';

    let prefix = '';
    if (block.listKind === 'bullet') {
      decimalCounter = 0;
      prefix = '<span class="word-list-marker">•</span>';
    } else if (block.listKind === 'decimal') {
      decimalCounter += 1;
      prefix = `<span class="word-list-marker">${decimalCounter}.</span>`;
    } else {
      decimalCounter = 0;
    }

    const imgBadge = block.hasImage
      ? `<span class="word-image-badge">🖼 ${escapeHtml(t('word.image.badge'))}</span>`
      : '';
    const selectedClass = block.blockId === selectedBlockId ? ' is-selected' : '';

    htmlParts.push(`
      <div class="word-block${selectedClass}" data-block-id="${escapeHtml(block.blockId)}"${blockStyle}>
        <span class="word-block-id">${escapeHtml(block.blockId)}</span>
        <${tag} class="word-block-content${alignClass}">${imgBadge}${prefix}${segmentsHtml || '&nbsp;'}</${tag}>
      </div>
    `);
    i++;
  }

  return { html: htmlParts.join(''), tableCount, firstTableId };
}

export class WordRevisionViewer {
  constructor({
    container = null,
    outlineContainer = null,
    paperContainer = null,
    reviewContainer = null,
    statsContainer = null,
    workspaceId,
    branchId,
    documentId,
    onTrace,
    onMutated,
    onStateChange,
    onRequestProposeEdit,
    onRequestPageSetup,
    onRequestInsertMedia,
    getModelConfig,
    onToast
  }) {
    this.container = container;
    this.outlineContainer = outlineContainer;
    this.paperContainer = paperContainer;
    this.reviewContainer = reviewContainer;
    this.statsContainer = statsContainer;
    this.isSplitLayout = Boolean(paperContainer);

    this.workspaceId = workspaceId;
    this.branchId = branchId || 'main';
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});
    this.onStateChange = onStateChange ?? (() => {});
    this.onRequestProposeEdit = onRequestProposeEdit ?? null;
    this.onRequestPageSetup = onRequestPageSetup ?? null;
    this.onRequestInsertMedia = onRequestInsertMedia ?? null;
    this.getModelConfig = getModelConfig ?? null;
    this.onToast = onToast ?? (() => {});

    this.projection = null;
    this.viewMode = 'revisions'; // 'revisions' | 'final' | 'original'
    this.selectedBlockId = '';
    this.firstTableId = '';
    this.tableCount = 0;
    this.markdownPreview = null;
    this.dragSourceBlockId = '';
    this.busyCommentIds = new Set();
  }

  setDocument(documentId) {
    this.documentId = documentId;
    this.selectedBlockId = '';
    this.markdownPreview = null;
  }

  setBranch(branchId) {
    this.branchId = branchId || 'main';
  }

  setViewMode(mode) {
    if (!['revisions', 'final', 'original'].includes(mode)) return;
    if (mode !== this.viewMode) {
      this.viewMode = mode;
      if (this.projection) this.render(this.projection);
    }
  }

  getSelectedBlock() {
    if (!this.selectedBlockId || !this.projection) return null;
    return (this.projection.blocks ?? []).find((b) => b.blockId === this.selectedBlockId) ?? null;
  }

  getActiveTableId() {
    if (this.selectedBlockId) {
      const parsed = parseTableCellId(this.selectedBlockId);
      if (parsed) return parsed.tableKey;
    }
    return this.firstTableId || '';
  }

  jumpToBlock(blockId) {
    if (!blockId) return false;
    const root = this.paperContainer || this.container;
    if (!root) return false;
    this.selectedBlockId = blockId;
    if (this.projection) this.render(this.projection);
    const target = root.querySelector(`[data-block-id="${CSS.escape(blockId)}"]`);
    if (!target) return false;
    target.scrollIntoView({ behavior: 'smooth', block: 'center' });
    target.classList.add('word-block-pulse');
    setTimeout(() => target.classList.remove('word-block-pulse'), 1400);
    return true;
  }

  async openMarkdownPreview() {
    const qs = new URLSearchParams({ documentId: this.documentId });
    const res = await fetch(`/api/word/markdown?${qs}`);
    if (!res.ok) {
      this.onTrace('word.markdown.err', { status: res.status });
      return;
    }
    const payload = await res.json();
    this.markdownPreview = payload.markdown ?? '';
    if (this.projection) this.render(this.projection);
  }

  async load() {
    const qs = new URLSearchParams({
      workspaceId: this.workspaceId,
      documentId: this.documentId,
      branchId: this.branchId || 'main'
    });
    const res = await fetch(`/api/word/projection?${qs}`);
    const errHost = this.paperContainer || this.container;
    if (!res.ok) {
      if (errHost) {
        errHost.innerHTML = `<div class="word-empty">${escapeHtml(t('word.loadError', { status: res.status }))}</div>`;
      }
      return;
    }

    const data = await res.json();
    this.render(data.projection ?? data);
  }

  render(projection) {
    this.projection = projection;
    const blocks = projection?.blocks ?? [];
    const revisions = projection?.pendingRevisions ?? [];
    const comments = projection?.comments ?? [];
    const pageSetup = projection?.pageSetup ?? null;
    const hf = projection?.headerFooter ?? null;
    const props = projection?.properties ?? null;

    if (this.selectedBlockId && !blocks.some((b) => b.blockId === this.selectedBlockId)) {
      this.selectedBlockId = '';
    }

    const headings = blocks.filter((b) => b.headingLevel);
    const outlineHintHtml = headings.length >= 2
      ? `<div class="word-outline-hint">${escapeHtml(t('word.outline.dragHint'))}</div>`
      : '';
    const outlineHtml = headings.length === 0
      ? `<div class="word-muted">${escapeHtml(t('word.outline.empty'))}</div>`
      : `${outlineHintHtml}${headings.map((h, idx) => {
          const lvl = Math.min(Math.max(Number(h.headingLevel) || 1, 1), 6);
          const active = h.blockId === this.selectedBlockId ? ' is-active' : '';
          return `<button type="button" class="word-outline-item lvl-${lvl}${active}" draggable="true" data-jump-block="${escapeHtml(h.blockId)}" data-heading-block-id="${escapeHtml(h.blockId)}" data-heading-level="${lvl}" data-heading-index="${idx}" title="${escapeHtml(h.plainText)}"><span class="word-outline-drag-handle" aria-hidden="true">⋮⋮</span><span class="word-outline-text">${escapeHtml(h.plainText || h.blockId)}</span></button>`;
        }).join('')}`;

    const { html: docHtml, tableCount, firstTableId } = renderBlocksWithTables(blocks, this.viewMode, this.selectedBlockId);
    this.tableCount = tableCount;
    this.firstTableId = firstTableId;

    const headerStripHtml = hf?.headerText
      ? `<div class="word-hf-strip"><span>${escapeHtml(hf.headerText)}</span><span>${escapeHtml(pageSetup?.pageSize ?? '')}</span></div>`
      : '';
    const footerStripHtml = (hf?.footerText || hf?.hasPageNumber)
      ? `<div class="word-hf-strip is-footer"><span>${escapeHtml(hf.footerText ?? '')}</span><span>${hf.hasPageNumber ? escapeHtml(t('word.hf.pageNumber')) : ''}</span></div>`
      : '';

    const metaParts = [];
    if (pageSetup?.pageSize) metaParts.push(`${pageSetup.pageSize} ${pageSetup.orientation === 'landscape' ? t('word.pageSetup.landscape') : t('word.pageSetup.portrait')}`);
    if (typeof props?.wordCount === 'number') metaParts.push(t('word.toolbar.words', { count: props.wordCount }));
    const metaChipHtml = metaParts.length > 0
      ? `<span class="word-meta-chip">${escapeHtml(metaParts.join(' · '))}</span>`
      : '';

    const revHtml = revisions.length === 0
      ? `<div class="word-muted">${escapeHtml(t('word.review.noRevisions'))}</div>`
      : revisions.map((rev) => {
          const isIns = rev.kind === 'ins';
          const badgeClass = isIns ? 'rev-badge-ins' : 'rev-badge-del';
          const badgeText = isIns ? t('word.review.ins') : t('word.review.del');
          return `
            <div class="rev-card" data-rev-id="${escapeHtml(rev.revisionId)}">
              <div class="rev-card-head">
                <span class="${badgeClass}">${escapeHtml(badgeText)} #${escapeHtml(rev.revisionId)}</span>
                <button type="button" class="word-jump-chip" data-jump-block="${escapeHtml(rev.blockId)}">${escapeHtml(rev.blockId)}</button>
                <span class="word-muted">${escapeHtml(rev.author || 'unknown')}</span>
              </div>
              <div class="rev-card-text">${escapeHtml(rev.text)}</div>
              <div class="rev-card-actions">
                <button type="button" class="btn-rev-accept" data-action="accept" data-rev-id="${escapeHtml(rev.revisionId)}">${escapeHtml(t('word.review.accept'))}</button>
                <button type="button" class="btn-rev-reject" data-action="reject" data-rev-id="${escapeHtml(rev.revisionId)}">${escapeHtml(t('word.review.reject'))}</button>
              </div>
            </div>
          `;
        }).join('');

    const commentHtml = comments.length === 0
      ? `<div class="word-muted">${escapeHtml(t('word.review.noComments'))}</div>`
      : comments.map((c) => {
          const isBusy = this.busyCommentIds.has(String(c.commentId));
          const busyAttr = isBusy ? ' disabled' : '';
          const adoptLabel = isBusy ? t('word.review.aiWorking') : t('word.review.aiAdopt');
          const rewriteLabel = isBusy ? t('word.review.aiWorking') : t('word.review.aiRewrite');
          return `
            <div class="rev-card" data-comment-card="${escapeHtml(c.commentId)}">
              <div class="rev-card-head">
                <span class="rev-badge-comment">${escapeHtml(t('word.review.comment'))} #${escapeHtml(c.commentId)}</span>
                <button type="button" class="word-jump-chip" data-jump-block="${escapeHtml(c.blockId)}">${escapeHtml(c.blockId)}</button>
                <span class="word-muted">${escapeHtml(c.author || 'unknown')}</span>
              </div>
              <div class="rev-card-text">${escapeHtml(c.text)}</div>
              <div class="word-comment-actions">
                <button type="button" class="word-ai-btn" data-comment-ai-adopt="${escapeHtml(c.commentId)}"${busyAttr}>${escapeHtml(adoptLabel)}</button>
                <button type="button" class="word-ai-btn word-ai-btn-secondary" data-comment-ai-rewrite="${escapeHtml(c.commentId)}"${busyAttr}>${escapeHtml(rewriteLabel)}</button>
                <button type="button" class="word-qb-btn" data-comment-reply="${escapeHtml(c.commentId)}"${busyAttr}>${escapeHtml(t('word.review.reply'))}</button>
                <button type="button" class="word-qb-btn" data-comment-delete="${escapeHtml(c.commentId)}"${busyAttr}>${escapeHtml(t('word.review.delete'))}</button>
              </div>
            </div>
          `;
        }).join('');

    const hasSelection = Boolean(this.selectedBlockId);
    const hasTable = Boolean(this.getActiveTableId());
    const qbLabel = hasSelection
      ? t('word.quickbar.selected', { id: this.selectedBlockId })
      : t('word.quickbar.hint');

    const quickbarHtml = `
      <div class="word-quickbar">
        <span class="word-quickbar-label">${escapeHtml(qbLabel)}</span>
        <button type="button" class="word-qb-btn" data-qb-style="Heading1" ${hasSelection ? '' : 'disabled'}>H1</button>
        <button type="button" class="word-qb-btn" data-qb-style="Heading2" ${hasSelection ? '' : 'disabled'}>H2</button>
        <button type="button" class="word-qb-btn" data-qb-style="Heading3" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.h3'))}</button>
        <button type="button" class="word-qb-btn" data-qb-style="Normal" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.body'))}</button>
        <span class="word-qb-sep"></span>
        <button type="button" class="word-qb-btn" data-qb-bold="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.bold'))}</button>
        <button type="button" class="word-qb-btn" data-qb-italic="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.italic'))}</button>
        <button type="button" class="word-qb-btn" data-qb-underline="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.underline'))}</button>
        <span class="word-qb-sep"></span>
        <button type="button" class="word-qb-btn" data-qb-align="left" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.alignLeft'))}</button>
        <button type="button" class="word-qb-btn" data-qb-align="center" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.alignCenter'))}</button>
        <button type="button" class="word-qb-btn" data-qb-align="right" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.alignRight'))}</button>
        <span class="word-qb-sep"></span>
        <button type="button" class="word-qb-btn" data-qb-list="bullet" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.bullet'))}</button>
        <button type="button" class="word-qb-btn" data-qb-list="decimal" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.decimal'))}</button>
        <span class="word-qb-sep"></span>
        <button type="button" class="word-qb-btn" data-qb-propose="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.proposeEdit'))}</button>
        <button type="button" class="word-qb-btn" data-qb-comment="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.comment'))}</button>
        <span class="word-qb-sep"></span>
        <button type="button" class="word-qb-btn" data-qb-table-row="1" ${hasTable ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.tableAddRow'))}</button>
        <button type="button" class="word-qb-btn" data-qb-table-style="1" ${hasTable ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.tableStyle'))}</button>
        <button type="button" class="word-qb-btn" data-qb-page-setup="1">${escapeHtml(t('word.quickbar.pageSetup'))}</button>
        <button type="button" class="word-qb-btn" data-qb-media="1">${escapeHtml(t('word.quickbar.insertImage'))}</button>
      </div>
    `;

    const mdModalHtml = this.markdownPreview !== null
      ? `
        <div class="word-md-backdrop" data-md-backdrop="1">
          <div class="word-md-dialog" role="dialog" aria-modal="true">
            <div class="word-md-header">
              <strong>${escapeHtml(t('word.md.title'))}</strong>
              <div>
                <button type="button" class="word-qb-btn" data-md-copy="1">${escapeHtml(t('word.md.copy'))}</button>
                <button type="button" class="word-qb-btn" data-md-close="1">${escapeHtml(t('common.close'))}</button>
              </div>
            </div>
            <pre class="word-md-body">${escapeHtml(this.markdownPreview)}</pre>
          </div>
        </div>
      `
      : '';

    if (this.isSplitLayout) {
      if (this.outlineContainer) {
        this.outlineContainer.innerHTML = outlineHtml;
      }
      if (this.statsContainer) {
        const paraCount = blocks.filter((b) => b.kind !== 'table_cell').length;
        const wordCount = typeof props?.wordCount === 'number'
          ? props.wordCount
          : blocks.reduce((acc, b) => acc + String(b.plainText || '').trim().split(/\s+/).filter(Boolean).length, 0);
        this.statsContainer.textContent = t('word.outline.stats', {
          words: wordCount,
          paras: paraCount,
          tables: tableCount
        });
      }
      if (this.paperContainer) {
        this.paperContainer.innerHTML = `
          ${quickbarHtml}
          <div class="word-paper-scroll">
            <article class="word-paper word-paper-sheet">
              <div class="word-paper-meta-row">
                <span class="word-muted"><code>${escapeHtml(this.documentId)}.docx</code></span>
                ${metaChipHtml}
              </div>
              ${headerStripHtml}
              ${docHtml || `<div class="word-muted">${escapeHtml(t('word.empty'))}</div>`}
              ${footerStripHtml}
            </article>
          </div>
          ${mdModalHtml}
        `;
      }
      if (this.reviewContainer) {
        this.reviewContainer.innerHTML = `
          <div class="word-review-bulk-bar">
            <button type="button" class="btn-rev-accept" data-bulk="accept" ${revisions.length === 0 ? 'disabled' : ''}>${escapeHtml(t('word.toolbar.acceptAll'))}</button>
            <button type="button" class="btn-rev-reject" data-bulk="reject" ${revisions.length === 0 ? 'disabled' : ''}>${escapeHtml(t('word.toolbar.rejectAll'))}</button>
          </div>
          <div class="word-section-title">${escapeHtml(t('word.review.revisionsTitle', { count: revisions.length }))}</div>
          <div class="word-card-stack">${revHtml}</div>
          <div class="word-section-title word-section-title-spaced">${escapeHtml(t('word.review.commentsTitle', { count: comments.length }))}</div>
          <div class="word-card-stack">${commentHtml}</div>
        `;
      }
    } else if (this.container) {
      this.container.innerHTML = `
        <div class="word-shell">
          <div class="word-toolbar">
            <div>
              <strong>${escapeHtml(t('word.toolbar.title'))}</strong>
              <span class="word-muted"> · <code>${escapeHtml(this.documentId)}.docx</code> · ${escapeHtml(t('word.toolbar.revisions', { count: revisions.length }))} · ${escapeHtml(t('word.toolbar.comments', { count: comments.length }))}</span>
              ${metaChipHtml}
            </div>
            <div class="word-toolbar-actions">
              <div class="word-view-tabs">
                <button type="button" class="word-view-btn${this.viewMode === 'revisions' ? ' active' : ''}" data-view-mode="revisions">${escapeHtml(t('word.toolbar.mode.revisions'))}</button>
                <button type="button" class="word-view-btn${this.viewMode === 'final' ? ' active' : ''}" data-view-mode="final">${escapeHtml(t('word.toolbar.mode.final'))}</button>
                <button type="button" class="word-view-btn${this.viewMode === 'original' ? ' active' : ''}" data-view-mode="original">${escapeHtml(t('word.toolbar.mode.original'))}</button>
              </div>
              <button type="button" class="btn-rev-accept" data-bulk="accept" ${revisions.length === 0 ? 'disabled' : ''}>${escapeHtml(t('word.toolbar.acceptAll'))}</button>
              <button type="button" class="btn-rev-reject" data-bulk="reject" ${revisions.length === 0 ? 'disabled' : ''}>${escapeHtml(t('word.toolbar.rejectAll'))}</button>
              <button type="button" class="word-qb-btn" data-export-md="1">${escapeHtml(t('word.toolbar.markdown'))}</button>
              <a class="btn-word-link" href="/api/word/export?documentId=${encodeURIComponent(this.documentId)}" target="_blank" rel="noopener">${escapeHtml(t('word.toolbar.export'))}</a>
            </div>
          </div>
          ${quickbarHtml}
          <div class="word-body-grid has-outline">
            <nav class="word-outline-rail" aria-label="${escapeHtml(t('word.outline.title'))}">
              <div class="word-outline-title">${escapeHtml(t('word.outline.title'))}</div>
              ${outlineHtml}
            </nav>
            <article class="word-paper">
              ${headerStripHtml}
              ${docHtml || `<div class="word-muted">${escapeHtml(t('word.empty'))}</div>`}
              ${footerStripHtml}
            </article>
            <aside class="word-review-pane">
              <div class="word-section-title">${escapeHtml(t('word.review.revisionsTitle', { count: revisions.length }))}</div>
              <div class="word-card-stack">${revHtml}</div>
              <div class="word-section-title word-section-title-spaced">${escapeHtml(t('word.review.commentsTitle', { count: comments.length }))}</div>
              <div class="word-card-stack">${commentHtml}</div>
            </aside>
          </div>
          ${mdModalHtml}
        </div>
      `;
    }

    this.bindEvents();
    this.onStateChange({
      viewMode: this.viewMode,
      selectedBlockId: this.selectedBlockId,
      revisionsCount: revisions.length,
      commentsCount: comments.length,
      blocksCount: blocks.length,
      tableCount
    });
  }

  _roots() {
    if (this.isSplitLayout) {
      return [this.outlineContainer, this.paperContainer, this.reviewContainer].filter(Boolean);
    }
    return this.container ? [this.container] : [];
  }

  _queryAll(selector) {
    const out = [];
    for (const root of this._roots()) {
      root.querySelectorAll(selector).forEach((el) => out.push(el));
    }
    return out;
  }

  bindEvents() {
    this._queryAll('[data-view-mode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const mode = btn.getAttribute('data-view-mode');
        if (mode) this.setViewMode(mode);
      });
    });

    this._queryAll('[data-jump-block]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const id = btn.getAttribute('data-jump-block');
        if (id) this.jumpToBlock(id);
      });
    });

    this._queryAll('.word-block[data-block-id], td[data-block-id]').forEach((el) => {
      el.addEventListener('click', (ev) => {
        if (ev.target?.closest?.('a, button')) return;
        const id = el.getAttribute('data-block-id');
        if (!id || id === this.selectedBlockId) return;
        this.selectedBlockId = id;
        this.render(this.projection);
      });
    });

    this._queryAll('[data-qb-style]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ styleId: btn.getAttribute('data-qb-style') }));
    });
    this._queryAll('[data-qb-bold]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ bold: true }));
    });
    this._queryAll('[data-qb-italic]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ italic: true }));
    });
    this._queryAll('[data-qb-underline]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ underline: true }));
    });
    this._queryAll('[data-qb-align]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ alignment: btn.getAttribute('data-qb-align') }));
    });
    this._queryAll('[data-qb-list]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ listKind: btn.getAttribute('data-qb-list') }));
    });

    this._queryAll('[data-qb-propose]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const block = this.getSelectedBlock();
        if (!block) return;
        if (this.onRequestProposeEdit) {
          this.onRequestProposeEdit(block);
          return;
        }
        const findText = window.prompt(t('word.proposeEdit.find'), block.plainText || '');
        if (findText === null) return;
        const replaceText = window.prompt(t('word.proposeEdit.replace'), findText);
        if (replaceText === null) return;
        await this.proposeEdit({ blockId: block.blockId, findText, replaceText });
      });
    });

    this._queryAll('[data-qb-comment]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (!this.selectedBlockId) return;
        const text = window.prompt(t('word.quickbar.promptComment'));
        if (!text || !text.trim()) return;
        await this.addComment(this.selectedBlockId, text.trim());
      });
    });

    this._queryAll('[data-qb-table-row]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const tableId = this.getActiveTableId();
        if (!tableId) {
          this.onToast(t('word.table.noTable'), true);
          return;
        }
        const raw = window.prompt(t('word.table.addRowPrompt'));
        if (!raw || !raw.trim()) return;
        const rowValues = raw.split(/[,，]/).map((s) => s.trim());
        await this.manageTable({ action: 'add_row', tableId, rowValues });
      });
    });

    this._queryAll('[data-qb-table-style]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const tableId = this.getActiveTableId();
        if (!tableId) {
          this.onToast(t('word.table.noTable'), true);
          return;
        }
        await this.manageTable({
          action: 'style_table',
          tableId,
          headerFillHex: '#E8F0FE',
          boldHeader: true,
          borderColorHex: '#C5D5F0'
        });
      });
    });

    this._queryAll('[data-qb-page-setup]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (this.onRequestPageSetup) {
          this.onRequestPageSetup(this.projection);
        }
      });
    });

    this._queryAll('[data-qb-media]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (this.onRequestInsertMedia) {
          this.onRequestInsertMedia(this.selectedBlockId || null);
        }
      });
    });

    this._queryAll('[data-action]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const revId = btn.getAttribute('data-rev-id');
        const accept = btn.getAttribute('data-action') === 'accept';
        if (!revId) return;
        await this.resolveRevisions([revId], accept);
      });
    });

    this._queryAll('[data-bulk]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const accept = btn.getAttribute('data-bulk') === 'accept';
        await this.resolveRevisions(null, accept);
      });
    });

    this._queryAll('[data-comment-ai-adopt]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-ai-adopt');
        if (!commentId) return;
        await this.applyCommentAction(commentId, 'adopt');
      });
    });

    this._queryAll('[data-comment-ai-rewrite]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-ai-rewrite');
        if (!commentId) return;
        await this.applyCommentAction(commentId, 'rewrite');
      });
    });

    this._queryAll('[data-comment-reply]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-reply');
        if (!commentId) return;
        const replyText = window.prompt(t('word.review.promptReply'));
        if (!replyText || !replyText.trim()) return;
        await this.manageSections({ action: 'reply_comment', commentId, replyText: replyText.trim() });
      });
    });

    this._queryAll('[data-comment-delete]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-delete');
        if (!commentId) return;
        await this.manageSections({ action: 'delete_comment', commentId });
      });
    });

    this._queryAll('[data-export-md]').forEach((btn) => {
      btn.addEventListener('click', () => this.openMarkdownPreview());
    });

    this._queryAll('[data-md-close]').forEach((btn) => {
      btn.addEventListener('click', () => {
        this.markdownPreview = null;
        this.render(this.projection);
      });
    });

    this._queryAll('[data-md-backdrop]').forEach((el) => {
      el.addEventListener('click', (ev) => {
        if (ev.target?.getAttribute?.('data-md-backdrop') === '1') {
          this.markdownPreview = null;
          this.render(this.projection);
        }
      });
    });

    this._queryAll('[data-md-copy]').forEach((btn) => {
      btn.addEventListener('click', async (ev) => {
        if (this.markdownPreview === null) return;
        try {
          await navigator.clipboard.writeText(this.markdownPreview);
          if (ev.currentTarget) ev.currentTarget.textContent = t('word.md.copied');
        } catch {
          // Ignore clipboard permission denial
        }
      });
    });

    this._bindOutlineDragEvents();
  }

  _isDescendantHeading(outlineItems, sourceId, targetId) {
    const srcIdx = outlineItems.findIndex((el) => el.getAttribute('data-heading-block-id') === sourceId);
    const tgtIdx = outlineItems.findIndex((el) => el.getAttribute('data-heading-block-id') === targetId);
    if (srcIdx < 0 || tgtIdx <= srcIdx) return false;
    const srcLvl = Number(outlineItems[srcIdx].getAttribute('data-heading-level') || '1');
    for (let i = srcIdx + 1; i <= tgtIdx; i++) {
      const lvl = Number(outlineItems[i].getAttribute('data-heading-level') || '1');
      if (lvl <= srcLvl) return false;
    }
    return true;
  }

  _clearOutlineDragClasses(outlineItems) {
    outlineItems.forEach((el) => {
      el.classList.remove('is-dragging', 'drop-before', 'drop-after', 'drop-invalid');
    });
  }

  _bindOutlineDragEvents() {
    const outlineItems = this._queryAll('.word-outline-item[data-heading-block-id]');
    if (outlineItems.length < 2) return;

    outlineItems.forEach((item, idx) => {
      item.addEventListener('dragstart', (ev) => {
        const sourceId = item.getAttribute('data-heading-block-id') || '';
        this.dragSourceBlockId = sourceId;
        item.classList.add('is-dragging');
        if (ev.dataTransfer) {
          ev.dataTransfer.effectAllowed = 'move';
          ev.dataTransfer.setData('text/plain', sourceId);
        }
      });

      item.addEventListener('dragover', (ev) => {
        const sourceId = this.dragSourceBlockId;
        const targetId = item.getAttribute('data-heading-block-id') || '';
        if (!sourceId || !targetId || sourceId === targetId) return;

        ev.preventDefault();
        outlineItems.forEach((el) => el.classList.remove('drop-before', 'drop-after', 'drop-invalid'));

        if (this._isDescendantHeading(outlineItems, sourceId, targetId)) {
          item.classList.add('drop-invalid');
          if (ev.dataTransfer) ev.dataTransfer.dropEffect = 'none';
          return;
        }

        const rect = item.getBoundingClientRect();
        const isAfter = (ev.clientY - rect.top) > rect.height / 2;
        item.classList.add(isAfter ? 'drop-after' : 'drop-before');
        if (ev.dataTransfer) ev.dataTransfer.dropEffect = 'move';
      });

      item.addEventListener('dragleave', () => {
        item.classList.remove('drop-before', 'drop-after', 'drop-invalid');
      });

      item.addEventListener('drop', async (ev) => {
        ev.preventDefault();
        const sourceId = this.dragSourceBlockId || ev.dataTransfer?.getData('text/plain') || '';
        const targetId = item.getAttribute('data-heading-block-id') || '';
        const rect = item.getBoundingClientRect();
        const position = (ev.clientY - rect.top) > rect.height / 2 ? 'after' : 'before';

        const invalid = this._isDescendantHeading(outlineItems, sourceId, targetId);
        this._clearOutlineDragClasses(outlineItems);
        this.dragSourceBlockId = '';

        if (!sourceId || !targetId || sourceId === targetId) return;
        if (invalid) {
          this.onToast(t('word.outline.invalidDrop'), true);
          return;
        }
        await this.reorderOutlineSection(sourceId, targetId, position);
      });

      item.addEventListener('dragend', () => {
        this._clearOutlineDragClasses(outlineItems);
        this.dragSourceBlockId = '';
      });

      item.addEventListener('keydown', async (ev) => {
        if (ev.key === 'Escape' && this.dragSourceBlockId) {
          this._clearOutlineDragClasses(outlineItems);
          this.dragSourceBlockId = '';
          return;
        }
        if (ev.altKey && (ev.key === 'ArrowUp' || ev.key === 'ArrowDown')) {
          ev.preventDefault();
          const sourceId = item.getAttribute('data-heading-block-id') || '';
          const neighborIdx = ev.key === 'ArrowUp' ? idx - 1 : idx + 1;
          if (neighborIdx < 0 || neighborIdx >= outlineItems.length) return;
          const targetId = outlineItems[neighborIdx].getAttribute('data-heading-block-id') || '';
          if (!sourceId || !targetId || this._isDescendantHeading(outlineItems, sourceId, targetId)) return;
          await this.reorderOutlineSection(sourceId, targetId, ev.key === 'ArrowUp' ? 'before' : 'after');
        }
      });
    });
  }

  async reorderOutlineSection(sourceHeadingBlockId, targetHeadingBlockId, position = 'before') {
    const res = await fetch('/api/word/outline/reorder', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        sourceHeadingBlockId,
        targetHeadingBlockId,
        position,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.outline.reorder.err', payload);
      this.onToast(payload.error || t('word.outline.reorderFailed'), true);
      return false;
    }
    this.onTrace('word.outline.reorder', payload.result ?? payload);
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
    this.onToast(t('word.outline.reordered'), false);
    return true;
  }

  async applyCommentAction(commentId, mode = 'adopt') {
    const cid = String(commentId);
    if (this.busyCommentIds.has(cid)) return false;
    this.busyCommentIds.add(cid);
    if (this.projection) this.render(this.projection);

    try {
      const cfg = typeof this.getModelConfig === 'function' ? this.getModelConfig() : null;
      const modelConfig = cfg && cfg.baseUrl && cfg.model
        ? { baseUrl: cfg.baseUrl, apiKey: cfg.apiKey || '', model: cfg.model }
        : null;

      const res = await fetch('/api/word/comments/apply', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          workspaceId: this.workspaceId,
          branchId: this.branchId,
          documentId: this.documentId,
          commentId: cid,
          mode,
          resolveComment: false,
          modelConfig,
          author: 'agent:word-ai'
        })
      });
      const payload = await res.json();
      if (!res.ok) {
        this.onTrace('word.comment.apply.err', payload);
        this.onToast(payload.error || t('word.review.aiFailed'), true);
        return false;
      }
      this.onTrace('word.comment.apply', payload.result ?? payload);
      const srcKey = `word.review.source.${payload.result?.source || 'deterministic'}`;
      const srcLabel = t(srcKey);
      if (payload.track?.projection) this.render(payload.track.projection);
      else await this.load();
      await this.onMutated(payload);
      this.onToast(t('word.review.aiApplied', { id: cid, source: srcLabel }), false);
      return true;
    } finally {
      this.busyCommentIds.delete(cid);
      if (this.projection) this.render(this.projection);
    }
  }

  async formatSelected(options) {
    if (!this.selectedBlockId) return;
    const res = await fetch('/api/word/format', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        blockIds: [this.selectedBlockId],
        ...options,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.format.err', payload);
      return;
    }
    this.onTrace('word.format', payload.result ?? payload);
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
  }

  async proposeEdit({ blockId, findText, replaceText }) {
    const res = await fetch('/api/word/propose-edit', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        blockId,
        findText: findText || '',
        replaceText: replaceText || '',
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.proposeEdit.err', payload);
      this.onToast(payload.error || 'Error', true);
      return false;
    }
    this.onTrace('word.proposeEdit', payload.edit ?? payload);
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
    this.onToast(t('word.proposeEdit.done'), false);
    return true;
  }

  async addComment(blockId, commentText) {
    const res = await fetch('/api/word/comments', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        blockId,
        commentText,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.comment.err', payload);
      return;
    }
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
  }

  async manageTable(options) {
    const res = await fetch('/api/word/table', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        ...options,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.table.err', payload);
      this.onToast(payload.error || 'Error', true);
      return false;
    }
    this.onTrace('word.table', payload.result ?? payload);
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
    this.onToast(t('word.table.updated'), false);
    return true;
  }

  async manageSections(options) {
    const res = await fetch('/api/word/sections', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        ...options,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.sections.err', payload);
      this.onToast(payload.error || 'Error', true);
      return false;
    }
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
    return true;
  }

  async insertMedia({ base64Data, contentType, anchorBlockId, position = 'after', widthIn = 4.5, altText = '' }) {
    const res = await fetch('/api/word/media', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        base64Data,
        contentType,
        anchorBlockId,
        position,
        widthIn,
        altText,
        author: 'human:studio'
      })
    });
    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.media.err', payload);
      this.onToast(payload.error || t('word.media.failed'), true);
      return false;
    }
    this.onTrace('word.media', payload.result ?? payload);
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
    this.onToast(t('word.media.inserted'), false);
    return true;
  }

  async resolveRevisions(revisionIds, accept) {
    const res = await fetch('/api/word/revisions/resolve', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        revisionIds,
        accept,
        author: 'human:studio'
      })
    });

    const payload = await res.json();
    if (!res.ok) {
      this.onTrace('word.resolve.err', payload);
      return;
    }

    this.onTrace('word.resolve', {
      accept,
      acceptedCount: payload.resolved?.acceptedCount ?? 0,
      rejectedCount: payload.resolved?.rejectedCount ?? 0,
      hotCommitId: payload.track?.hotCommitId,
      coldCommitHash: payload.track?.coldCommitHash
    });

    if (payload.track?.projection) {
      this.render(payload.track.projection);
    } else {
      await this.load();
    }

    await this.onMutated(payload);
  }
}
