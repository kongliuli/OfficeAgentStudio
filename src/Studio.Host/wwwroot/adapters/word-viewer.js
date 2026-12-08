// src/Studio.Host/wwwroot/adapters/word-viewer.js

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function renderSegment(seg, viewMode) {
  if (viewMode === 'final' && seg.kind === 'del') return '';
  if (viewMode === 'original' && seg.kind === 'ins') return '';

  const safe = escapeHtml(seg.text);
  let inner = safe;
  if (seg.bold) inner = `<strong>${inner}</strong>`;
  if (seg.italic) inner = `<em>${inner}</em>`;

  if (viewMode === 'revisions') {
    if (seg.kind === 'del') {
      const title = escapeHtml(`删除 #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<del class="rev-del" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}">${inner}</del>`;
    }
    if (seg.kind === 'ins') {
      const title = escapeHtml(`新增 #${seg.revisionId ?? ''} · ${seg.author ?? ''}`);
      return `<ins class="rev-ins" data-rev-id="${escapeHtml(seg.revisionId ?? '')}" title="${title}">${inner}</ins>`;
    }
  }

  return `<span>${inner}</span>`;
}

function parseTableCellId(blockId) {
  const m = /^tbl_(\d+)_r(\d+)_c(\d+)$/i.exec(String(blockId ?? ''));
  if (!m) return null;
  return { tableKey: `tbl_${m[1]}`, row: Number(m[2]), col: Number(m[3]) };
}

function renderBlocksWithTables(blocks, viewMode) {
  const htmlParts = [];
  let i = 0;

  while (i < blocks.length) {
    const block = blocks[i];
    const parsed = block.kind === 'table_cell' ? parseTableCellId(block.blockId) : null;

    if (parsed) {
      const tableKey = parsed.tableKey;
      const rowsMap = new Map();
      let maxCol = 1;

      while (i < blocks.length) {
        const cur = blocks[i];
        const info = cur.kind === 'table_cell' ? parseTableCellId(cur.blockId) : null;
        if (!info || info.tableKey !== tableKey) break;
        if (!rowsMap.has(info.row)) rowsMap.set(info.row, new Map());
        rowsMap.get(info.row).set(info.col, cur);
        if (info.col > maxCol) maxCol = info.col;
        i++;
      }

      const sortedRows = [...rowsMap.keys()].sort((a, b) => a - b);
      const rowsHtml = sortedRows.map((rNum) => {
        const colMap = rowsMap.get(rNum);
        const cells = [];
        for (let c = 1; c <= maxCol; c++) {
          const cellBlock = colMap.get(c);
          if (!cellBlock) {
            cells.push('<td></td>');
          } else {
            const segs = (cellBlock.segments ?? []).map((s) => renderSegment(s, viewMode)).join('');
            cells.push(
              `<td data-block-id="${escapeHtml(cellBlock.blockId)}"><span class="word-cell-tag">${escapeHtml(cellBlock.blockId)}</span>${segs || '&nbsp;'}</td>`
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
    htmlParts.push(`
      <div class="word-block" data-block-id="${escapeHtml(block.blockId)}">
        <span class="word-block-id">${escapeHtml(block.blockId)}</span>
        <${tag} class="word-block-content">${segmentsHtml || '&nbsp;'}</${tag}>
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
  }

  setDocument(documentId) {
    this.documentId = documentId;
  }

  async load() {
    const qs = new URLSearchParams({
      workspaceId: this.workspaceId,
      documentId: this.documentId
    });
    const res = await fetch(`/api/word/projection?${qs}`);
    if (!res.ok) {
      this.container.innerHTML = `<div class="word-empty">加载 Word 文档失败（HTTP ${res.status}）</div>`;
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

    const docHtml = renderBlocksWithTables(blocks, this.viewMode);

    const revHtml = revisions.length === 0
      ? '<div class="word-muted">当前无待审批修订</div>'
      : revisions.map((rev) => {
          const isIns = rev.kind === 'ins';
          const badgeClass = isIns ? 'rev-badge-ins' : 'rev-badge-del';
          const badgeText = isIns ? '新增' : '删除';
          return `
            <div class="rev-card" data-rev-id="${escapeHtml(rev.revisionId)}">
              <div class="rev-card-head">
                <span class="${badgeClass}">${badgeText} #${escapeHtml(rev.revisionId)}</span>
                <span class="word-muted">${escapeHtml(rev.blockId)} · ${escapeHtml(rev.author || 'unknown')}</span>
              </div>
              <div class="rev-card-text">${escapeHtml(rev.text)}</div>
              <div class="rev-card-actions">
                <button class="btn-rev-accept" data-action="accept" data-rev-id="${escapeHtml(rev.revisionId)}">✓ 接受</button>
                <button class="btn-rev-reject" data-action="reject" data-rev-id="${escapeHtml(rev.revisionId)}">✕ 拒绝</button>
              </div>
            </div>
          `;
        }).join('');

    const commentHtml = comments.length === 0
      ? '<div class="word-muted">暂无批注</div>'
      : comments.map((c) => `
          <div class="rev-card">
            <div class="rev-card-head">
              <span class="rev-badge-comment">批注 #${escapeHtml(c.commentId)}</span>
              <span class="word-muted">${escapeHtml(c.blockId)} · ${escapeHtml(c.author || 'unknown')}</span>
            </div>
            <div class="rev-card-text">${escapeHtml(c.text)}</div>
          </div>
        `).join('');

    this.container.innerHTML = `
      <div class="word-shell">
        <div class="word-toolbar">
          <div>
            <strong>Word 原生修订视图</strong>
            <span class="word-muted"> · <code>${escapeHtml(this.documentId)}.docx</code> · 修订 ${revisions.length} · 批注 ${comments.length}</span>
          </div>
          <div class="word-toolbar-actions">
            <div class="word-view-tabs">
              <button class="word-view-btn${this.viewMode === 'revisions' ? ' active' : ''}" data-view-mode="revisions">修订视图</button>
              <button class="word-view-btn${this.viewMode === 'final' ? ' active' : ''}" data-view-mode="final">最终态</button>
              <button class="word-view-btn${this.viewMode === 'original' ? ' active' : ''}" data-view-mode="original">原始态</button>
            </div>
            <button class="btn-rev-accept" data-bulk="accept" ${revisions.length === 0 ? 'disabled' : ''}>全部接受</button>
            <button class="btn-rev-reject" data-bulk="reject" ${revisions.length === 0 ? 'disabled' : ''}>全部拒绝</button>
            <a class="btn-word-link" href="/api/word/export?documentId=${encodeURIComponent(this.documentId)}" target="_blank" rel="noopener">导出 .docx</a>
          </div>
        </div>
        <div class="word-body-grid">
          <article class="word-paper">${docHtml || '<div class="word-muted">空白文档</div>'}</article>
          <aside class="word-review-pane">
            <div class="word-section-title">待审批修订 (${revisions.length})</div>
            <div class="word-card-stack">${revHtml}</div>
            <div class="word-section-title" style="margin-top:14px;">审阅批注 (${comments.length})</div>
            <div class="word-card-stack">${commentHtml}</div>
          </aside>
        </div>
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
