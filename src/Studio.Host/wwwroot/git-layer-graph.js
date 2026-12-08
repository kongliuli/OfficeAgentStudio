// src/Studio.Host/wwwroot/git-layer-graph.js
// LayerFS 风格分层 Git 拓扑线渲染器（SVG 泳道曲线 + Base/Delta 分层节点）
import { t } from './i18n.js?v=0.9.0';

const LANE_COLORS = ['#4f46e5', '#10b981', '#f59e0b', '#ec4899', '#0ea5e9', '#8b5cf6'];
const ROW_HEIGHT = 64;
const LANE_SPACING = 20;
const LEFT_PAD = 16;

function escapeHtml(text) {
  return String(text ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function formatFriendlyTitle(message) {
  const msg = String(message ?? '').trim();
  if (!msg || msg === 'Initial workbook') return t('history.initLayer');
  if (msg === 'Manual checkpoint') return t('history.manualLayer');
  if (msg.startsWith('Import Excel ')) return t('history.importExcel', { name: msg.slice(13) });
  if (msg.startsWith('Import Word ')) return t('history.importWord', { name: msg.slice(12) });
  if (msg.startsWith('Import PPT ')) return t('history.importPpt', { name: msg.slice(11) });
  return msg;
}

function formatFriendlyTime(isoStr) {
  const d = new Date(isoStr);
  if (Number.isNaN(d.getTime())) return '';
  const diffSec = Math.floor((Date.now() - d.getTime()) / 1000);
  if (diffSec < 60) return t('history.justNow');
  if (diffSec < 3600) return t('history.minsAgo', { n: Math.floor(diffSec / 60) });
  return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

function assignLanes(commits, branches, activeBranchId) {
  const commitMap = new Map(commits.map((c) => [c.commitId, c]));
  const laneOf = new Map();
  const branchBadges = new Map(); // commitId -> [{ branchId, color, isActive }]

  // Build ordered branch list with main first
  const sortedBranches = [...branches].sort((a, b) => {
    if (a.branchId === 'main') return -1;
    if (b.branchId === 'main') return 1;
    return a.branchId.localeCompare(b.branchId);
  });

  // Walk each branch head back to root to claim lanes cleanly
  sortedBranches.forEach((br, idx) => {
    const lane = idx;
    const color = LANE_COLORS[lane % LANE_COLORS.length];
    if (!branchBadges.has(br.headCommitId)) branchBadges.set(br.headCommitId, []);
    branchBadges.get(br.headCommitId).push({
      branchId: br.branchId,
      label: br.branchId === 'main' ? t('history.mainBadge') : br.branchId,
      color,
      isActive: br.branchId === activeBranchId
    });

    let cur = br.headCommitId;
    const guard = new Set();
    while (cur && !guard.has(cur)) {
      guard.add(cur);
      if (!laneOf.has(cur)) {
        laneOf.set(cur, lane);
      }
      cur = commitMap.get(cur)?.parentCommitId ?? null;
    }
  });

  // Fallback for any detached commits
  for (const c of commits) {
    if (!laneOf.has(c.commitId)) {
      laneOf.set(c.commitId, 0);
    }
  }

  const maxLane = Math.max(0, ...laneOf.values());
  return { laneOf, branchBadges, maxLane };
}

function collectLayerChain(commitId, commitMap) {
  const chain = new Set();
  let cur = commitId;
  while (cur && !chain.has(cur)) {
    chain.add(cur);
    const meta = commitMap.get(cur);
    if (!meta || meta.isKeyframe) break;
    cur = meta.parentCommitId;
  }
  return chain;
}

export function renderLayerFsGitGraph({
  container,
  graph,
  activeBranchId,
  selectedDiffCommits,
  onSelectionChange,
  onRestore,
  onForkFromCommit,
  onReplayCommit
}) {
  container.innerHTML = '';
  const commits = graph?.commits ?? [];
  const branches = graph?.branches ?? [];

  if (commits.length === 0) {
    container.innerHTML = `<div class="drawer-sub" style="padding:14px 6px;">${escapeHtml(t('history.empty'))}</div>`;
    return;
  }

  const commitMap = new Map(commits.map((c) => [c.commitId, c]));
  const indexById = new Map(commits.map((c, i) => [c.commitId, i]));
  const { laneOf, branchBadges, maxLane } = assignLanes(commits, branches, activeBranchId);
  const activeHeadId = branches.find((b) => b.branchId === activeBranchId)?.headCommitId ?? commits[0]?.commitId;

  const svgWidth = LEFT_PAD * 2 + maxLane * LANE_SPACING + 12;
  const svgHeight = commits.length * ROW_HEIGHT;

  const wrap = document.createElement('div');
  wrap.className = 'layerfs-graph-wrap';

  // Build SVG edges + nodes
  const svgParts = [];
  svgParts.push(`<svg class="layerfs-svg" width="${svgWidth}" height="${svgHeight}" viewBox="0 0 ${svgWidth} ${svgHeight}" aria-hidden="true">`);

  // 1. Edges (child -> parent)
  for (let i = 0; i < commits.length; i++) {
    const c = commits[i];
    if (!c.parentCommitId || !indexById.has(c.parentCommitId)) continue;
    const pIdx = indexById.get(c.parentCommitId);
    const cLane = laneOf.get(c.commitId) ?? 0;
    const pLane = laneOf.get(c.parentCommitId) ?? 0;

    const x1 = LEFT_PAD + cLane * LANE_SPACING;
    const y1 = i * ROW_HEIGHT + ROW_HEIGHT / 2;
    const x2 = LEFT_PAD + pLane * LANE_SPACING;
    const y2 = pIdx * ROW_HEIGHT + ROW_HEIGHT / 2;
    const color = LANE_COLORS[cLane % LANE_COLORS.length];

    if (x1 === x2) {
      svgParts.push(`<line class="layerfs-edge" data-cid="${escapeHtml(c.commitId)}" x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}" stroke="${color}" stroke-width="2.2" stroke-linecap="round" />`);
    } else {
      const midY = (y1 + y2) / 2;
      svgParts.push(`<path class="layerfs-edge" data-cid="${escapeHtml(c.commitId)}" d="M ${x1} ${y1} C ${x1} ${midY}, ${x2} ${midY}, ${x2} ${y2}" fill="none" stroke="${color}" stroke-width="2.2" stroke-linecap="round" />`);
    }
  }

  // 2. Nodes (Base Layer double ring vs Delta Layer ring)
  for (let i = 0; i < commits.length; i++) {
    const c = commits[i];
    const lane = laneOf.get(c.commitId) ?? 0;
    const cx = LEFT_PAD + lane * LANE_SPACING;
    const cy = i * ROW_HEIGHT + ROW_HEIGHT / 2;
    const color = LANE_COLORS[lane % LANE_COLORS.length];
    const isHead = c.commitId === activeHeadId;

    if (isHead) {
      svgParts.push(`<circle class="layerfs-head-halo" cx="${cx}" cy="${cy}" r="10" fill="${color}" fill-opacity="0.18" />`);
    }
    if (c.isKeyframe) {
      // Base Layer: double ring filled
      svgParts.push(`<circle class="layerfs-node" data-cid="${escapeHtml(c.commitId)}" cx="${cx}" cy="${cy}" r="6.5" fill="#ffffff" stroke="${color}" stroke-width="2.5" />`);
      svgParts.push(`<circle cx="${cx}" cy="${cy}" r="3" fill="${color}" />`);
    } else {
      // Delta Overlay Layer: clean hollow ring
      svgParts.push(`<circle class="layerfs-node" data-cid="${escapeHtml(c.commitId)}" cx="${cx}" cy="${cy}" r="5" fill="#ffffff" stroke="${color}" stroke-width="2.2" />`);
    }
  }

  svgParts.push('</svg>');

  // Build rows aligned 1:1 with SVG nodes
  const rowsHost = document.createElement('div');
  rowsHost.className = 'layerfs-rows';

  commits.forEach((commit, idx) => {
    const layerNum = commits.length - idx;
    const isHead = commit.commitId === activeHeadId;
    const badges = branchBadges.get(commit.commitId) ?? [];
    const safeCid = escapeHtml(commit.commitId);
    const titleLabel = formatFriendlyTitle(commit.message);
    const timeLabel = formatFriendlyTime(commit.createdAtUtc);
    const layerTag = commit.isKeyframe
      ? t('history.baseLayer')
      : t('history.deltaLayer', { depth: Number(commit.depthFromKeyframe) || 1 });

    const row = document.createElement('div');
    row.className = `layerfs-row${isHead ? ' is-head' : ''}`;
    row.dataset.cid = commit.commitId;
    row.style.height = `${ROW_HEIGHT}px`;

    const badgeHtml = badges
      .map((b) => `<span class="layerfs-branch-pill" style="background:${b.color}18;color:${b.color};border-color:${b.color}44;">${escapeHtml(b.label)}</span>`)
      .join('');

    row.innerHTML = `
      <div class="layerfs-row-main">
        <div class="layerfs-row-top">
          <div class="layerfs-row-title-wrap">
            <input type="checkbox" class="commit-check" data-cid="${safeCid}" title="${escapeHtml(t('history.checkTitle'))}" />
            <span class="layerfs-layer-id">L${layerNum}</span>
            <span class="layerfs-title" title="${escapeHtml(titleLabel)}">${escapeHtml(titleLabel)}</span>
          </div>
          <div class="layerfs-badges">${badgeHtml}</div>
        </div>
        <div class="layerfs-row-bottom">
          <span class="layerfs-meta">${escapeHtml(layerTag)} · ${escapeHtml(timeLabel)}</span>
          <div class="layerfs-row-actions">
            <button type="button" class="layerfs-act-btn" data-act="replay" title="${escapeHtml(t('history.replayTitle'))}">▶</button>
            <button type="button" class="layerfs-act-btn" data-act="fork" title="${escapeHtml(t('history.forkTitle'))}">⎇</button>
            <button type="button" class="layerfs-act-btn primary" data-act="restore" title="${escapeHtml(t('history.restoreTitle'))}">${escapeHtml(t('common.restore'))}</button>
          </div>
        </div>
      </div>
    `;

    // Hover highlights LayerFS dependency chain back to Base Layer
    row.addEventListener('mouseenter', () => {
      const chain = collectLayerChain(commit.commitId, commitMap);
      rowsHost.querySelectorAll('.layerfs-row').forEach((r) => {
        r.classList.toggle('in-chain', chain.has(r.dataset.cid));
      });
    });
    row.addEventListener('mouseleave', () => {
      rowsHost.querySelectorAll('.layerfs-row.in-chain').forEach((r) => r.classList.remove('in-chain'));
    });

    const chk = row.querySelector('.commit-check');
    chk.addEventListener('click', (e) => {
      e.stopPropagation();
      if (chk.checked) {
        selectedDiffCommits.push(commit.commitId);
        if (selectedDiffCommits.length > 2) {
          const removed = selectedDiffCommits.shift();
          const oldBox = rowsHost.querySelector(`.commit-check[data-cid="${CSS.escape(removed)}"]`);
          if (oldBox) oldBox.checked = false;
        }
      } else {
        const i = selectedDiffCommits.indexOf(commit.commitId);
        if (i >= 0) selectedDiffCommits.splice(i, 1);
      }
      onSelectionChange?.(selectedDiffCommits.length);
    });

    row.querySelector('[data-act="fork"]').addEventListener('click', (e) => {
      e.stopPropagation();
      onForkFromCommit?.(commit);
    });

    row.querySelector('[data-act="replay"]').addEventListener('click', (e) => {
      e.stopPropagation();
      onReplayCommit?.(commit, titleLabel);
    });

    row.querySelector('[data-act="restore"]').addEventListener('click', (e) => {
      e.stopPropagation();
      onRestore?.(commit, titleLabel, timeLabel);
    });

    rowsHost.appendChild(row);
  });

  const svgHost = document.createElement('div');
  svgHost.className = 'layerfs-svg-host';
  svgHost.style.width = `${svgWidth}px`;
  svgHost.innerHTML = svgParts.join('');

  wrap.append(svgHost, rowsHost);
  container.appendChild(wrap);
}
