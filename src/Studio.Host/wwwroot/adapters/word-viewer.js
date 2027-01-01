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

  while (i < blocks.length) {
    const block = blocks[i];
    const parsed = block.kind === 'table_cell' ? parseTableCellId(block.blockId) : null;

    if (parsed) {
      decimalCounter = 0;
      const tableKey = parsed.tableKey;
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
            const inner = cellBlocks
              .map((cb) => (cb.segments ?? []).map((s) => renderSegment(s, viewMode)).join('') || '&nbsp;')
              .join('<br/>');
            cells.push(
              `<td data-block-id="${escapeHtml(firstId)}"><span class="word-cell-tag">${escapeHtml(firstId)}</span>${inner}</td>`
            );
          }
        }
        return `<tr>${cells.join('')}</tr>`;
      }).join('');

      htmlParts.push(`<div class="word-table-wrap"><table class="word-table">${rowsHtml}</table></div>`);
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

  return htmlParts.join('');
}

export class WordRevisionViewer {
  constructor({ container, workspaceId, branchId, documentId, onTrace, onMutated }) {
    this.container = container;
    this.workspaceId = workspaceId;
    this.branchId = branchId;
    this.documentId = documentId;
    this.onTrace = onTrace ?? (() => {});
    this.onMutated = onMutated ?? (() => {});
    this.projection = null;
    this.viewMode = 'revisions'; // 'revisions' | 'final' | 'original'
    this.selectedBlockId = '';
    this.markdownPreview = null;
  }

  setDocument(documentId) {
    this.documentId = documentId;
    this.selectedBlockId = '';
    this.markdownPreview = null;
  }

  async load() {
    const qs = new URLSearchParams({
      workspaceId: this.workspaceId,
      documentId: this.documentId
    });
    const res = await fetch(`/api/word/projection?${qs}`);
    if (!res.ok) {
      this.container.innerHTML = `<div class="word-empty">${escapeHtml(t('word.loadError', { status: res.status }))}</div>`;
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
    const outlineHtml = headings.length === 0
      ? `<div class="word-muted">${escapeHtml(t('word.outline.empty'))}</div>`
      : headings.map((h) => {
          const lvl = Math.min(Math.max(Number(h.headingLevel) || 1, 1), 6);
          const active = h.blockId === this.selectedBlockId ? ' is-active' : '';
          return `<button type="button" class="word-outline-item lvl-${lvl}${active}" data-jump-block="${escapeHtml(h.blockId)}" title="${escapeHtml(h.plainText)}">${escapeHtml(h.plainText || h.blockId)}</button>`;
        }).join('');

    const docHtml = renderBlocksWithTables(blocks, this.viewMode, this.selectedBlockId);

    const headerStripHtml = hf?.headerText
      ? `<div class="word-hf-strip"><span>${escapeHtml(hf.headerText)}</span><span>${escapeHtml(pageSetup?.pageSize ?? '')}</span></div>`
      : '';
    const footerStripHtml = (hf?.footerText || hf?.hasPageNumber)
      ? `<div class="word-hf-strip is-footer"><span>${escapeHtml(hf.footerText ?? '')}</span><span>${hf.hasPageNumber ? escapeHtml(t('word.hf.pageNumber')) : ''}</span></div>`
      : '';

    const metaParts = [];
    if (pageSetup?.pageSize) metaParts.push(`${pageSetup.pageSize} ${pageSetup.orientation === 'landscape' ? 'Landscape' : 'Portrait'}`);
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
                <span class="word-muted">${escapeHtml(rev.blockId)} · ${escapeHtml(rev.author || 'unknown')}</span>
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
      : comments.map((c) => `
          <div class="rev-card">
            <div class="rev-card-head">
              <span class="rev-badge-comment">${escapeHtml(t('word.review.comment'))} #${escapeHtml(c.commentId)}</span>
              <span class="word-muted">${escapeHtml(c.blockId)} · ${escapeHtml(c.author || 'unknown')}</span>
            </div>
            <div class="rev-card-text">${escapeHtml(c.text)}</div>
            <div class="word-comment-actions">
              <button type="button" class="word-qb-btn" data-comment-reply="${escapeHtml(c.commentId)}">${escapeHtml(t('word.review.reply'))}</button>
              <button type="button" class="word-qb-btn" data-comment-delete="${escapeHtml(c.commentId)}">${escapeHtml(t('word.review.delete'))}</button>
            </div>
          </div>
        `).join('');

    const hasSelection = Boolean(this.selectedBlockId);
    const qbLabel = hasSelection
      ? t('word.quickbar.selected', { id: this.selectedBlockId })
      : t('word.quickbar.hint');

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
        <div class="word-quickbar">
          <span class="word-quickbar-label">${escapeHtml(qbLabel)}</span>
          <button type="button" class="word-qb-btn" data-qb-style="Heading1" ${hasSelection ? '' : 'disabled'}>H1</button>
          <button type="button" class="word-qb-btn" data-qb-style="Heading2" ${hasSelection ? '' : 'disabled'}>H2</button>
          <button type="button" class="word-qb-btn" data-qb-style="Normal" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.body'))}</button>
          <span class="word-qb-sep"></span>
          <button type="button" class="word-qb-btn" data-qb-bold="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.bold'))}</button>
          <button type="button" class="word-qb-btn" data-qb-align="left" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.alignLeft'))}</button>
          <button type="button" class="word-qb-btn" data-qb-align="center" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.alignCenter'))}</button>
          <span class="word-qb-sep"></span>
          <button type="button" class="word-qb-btn" data-qb-comment="1" ${hasSelection ? '' : 'disabled'}>${escapeHtml(t('word.quickbar.comment'))}</button>
        </div>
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
            <div class="word-section-title" style="margin-top:14px;">${escapeHtml(t('word.review.commentsTitle', { count: comments.length }))}</div>
            <div class="word-card-stack">${commentHtml}</div>
          </aside>
        </div>
        ${mdModalHtml}
      </div>
    `;

    this.bindEvents();
  }

  bindEvents() {
    this.container.querySelectorAll('[data-view-mode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const mode = btn.getAttribute('data-view-mode');
        if (mode && mode !== this.viewMode) {
          this.viewMode = mode;
          this.render(this.projection);
        }
      });
    });

    this.container.querySelectorAll('[data-jump-block]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const id = btn.getAttribute('data-jump-block');
        if (!id) return;
        this.selectedBlockId = id;
        this.render(this.projection);
        const target = this.container.querySelector(`[data-block-id="${CSS.escape(id)}"]`);
        if (target) target.scrollIntoView({ behavior: 'smooth', block: 'center' });
      });
    });

    this.container.querySelectorAll('.word-block[data-block-id]').forEach((el) => {
      el.addEventListener('click', (ev) => {
        if (ev.target?.closest?.('a, button')) return;
        const id = el.getAttribute('data-block-id');
        if (!id || id === this.selectedBlockId) return;
        this.selectedBlockId = id;
        this.render(this.projection);
      });
    });

    this.container.querySelectorAll('[data-qb-style]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ styleId: btn.getAttribute('data-qb-style') }));
    });
    this.container.querySelectorAll('[data-qb-bold]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ bold: true }));
    });
    this.container.querySelectorAll('[data-qb-align]').forEach((btn) => {
      btn.addEventListener('click', () => this.formatSelected({ alignment: btn.getAttribute('data-qb-align') }));
    });
    this.container.querySelector('[data-qb-comment]')?.addEventListener('click', async () => {
      if (!this.selectedBlockId) return;
      const text = window.prompt(t('word.quickbar.promptComment'));
      if (!text || !text.trim()) return;
      await this.addComment(this.selectedBlockId, text.trim());
    });

    this.container.querySelectorAll('[data-action]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const revId = btn.getAttribute('data-rev-id');
        const accept = btn.getAttribute('data-action') === 'accept';
        if (!revId) return;
        await this.resolveRevisions([revId], accept);
      });
    });

    this.container.querySelectorAll('[data-bulk]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const accept = btn.getAttribute('data-bulk') === 'accept';
        await this.resolveRevisions(null, accept);
      });
    });

    this.container.querySelectorAll('[data-comment-reply]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-reply');
        if (!commentId) return;
        const replyText = window.prompt(t('word.review.promptReply'));
        if (!replyText || !replyText.trim()) return;
        await this.manageSections({ action: 'reply_comment', commentId, replyText: replyText.trim() });
      });
    });

    this.container.querySelectorAll('[data-comment-delete]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const commentId = btn.getAttribute('data-comment-delete');
        if (!commentId) return;
        await this.manageSections({ action: 'delete_comment', commentId });
      });
    });

    this.container.querySelector('[data-export-md]')?.addEventListener('click', async () => {
      const qs = new URLSearchParams({ documentId: this.documentId });
      const res = await fetch(`/api/word/markdown?${qs}`);
      if (!res.ok) {
        this.onTrace('word.markdown.err', { status: res.status });
        return;
      }
      const payload = await res.json();
      this.markdownPreview = payload.markdown ?? '';
      this.render(this.projection);
    });

    this.container.querySelector('[data-md-close]')?.addEventListener('click', () => {
      this.markdownPreview = null;
      this.render(this.projection);
    });

    this.container.querySelector('[data-md-backdrop]')?.addEventListener('click', (ev) => {
      if (ev.target?.getAttribute?.('data-md-backdrop') === '1') {
        this.markdownPreview = null;
        this.render(this.projection);
      }
    });

    this.container.querySelector('[data-md-copy]')?.addEventListener('click', async (ev) => {
      if (this.markdownPreview === null) return;
      try {
        await navigator.clipboard.writeText(this.markdownPreview);
        const btn = ev.currentTarget;
        if (btn) btn.textContent = t('word.md.copied');
      } catch {
        // Ignore clipboard permission denial
      }
    });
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
      return;
    }
    if (payload.track?.projection) this.render(payload.track.projection);
    else await this.load();
    await this.onMutated(payload);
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
