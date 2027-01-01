// src/Studio.Web.Core/components/version-graph.js
// CSP-compliant LayerFS SVG version graph renderer (zero inline styles or inline event handlers).

import { clearElement, createElement } from '../dom.js';
import { t } from '../i18n.js';

const SVG_NS = 'http://www.w3.org/2000/svg';
const LANE_COLORS = ['#4f46e5', '#059669', '#d97706', '#dc2626', '#0284c7', '#7c3aed'];
const ROW_HEIGHT = 64;
const LANE_SPACING = 18;
const LEFT_PAD = 14;

function svgEl(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [k, v] of Object.entries(attrs)) {
    node.setAttribute(k, String(v));
  }
  return node;
}

function formatFriendlyTitle(message) {
  const msg = String(message ?? '').trim();
  if (!msg || msg === 'Initial workbook') return t('versions.initLayer');
  if (msg === 'Manual checkpoint') return t('versions.manualLayer');
  return msg;
}

function formatFriendlyTime(isoStr) {
  if (!isoStr) return '';
  const d = new Date(isoStr);
  if (Number.isNaN(d.getTime())) return '';
  const diffSec = Math.floor((Date.now() - d.getTime()) / 1000);
  if (diffSec < 60) return t('versions.justNow');
  if (diffSec < 3600) return t('versions.minsAgo', { n: Math.floor(diffSec / 60) });
  return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

function assignLanes(commits, branches, activeBranchId) {
  const commitMap = new Map(commits.map((c) => [c.commitId, c]));
  const laneOf = new Map();
  const branchBadges = new Map();

  const sortedBranches = [...branches].sort((a, b) => {
    if (a.branchId === 'main') return -1;
    if (b.branchId === 'main') return 1;
    return String(a.branchId).localeCompare(String(b.branchId));
  });

  sortedBranches.forEach((br, idx) => {
    const lane = idx;
    const laneIndex = lane % LANE_COLORS.length;
    if (!branchBadges.has(br.headCommitId)) branchBadges.set(br.headCommitId, []);
    branchBadges.get(br.headCommitId).push({
      branchId: br.branchId,
      label: br.branchId === 'main' ? t('versions.mainBadge') : br.branchId,
      laneIndex,
      isActive: br.branchId === activeBranchId
    });

    let cur = br.headCommitId;
    const guard = new Set();
    while (cur && !guard.has(cur)) {
      guard.add(cur);
      if (!laneOf.has(cur)) laneOf.set(cur, lane);
      cur = commitMap.get(cur)?.parentCommitId ?? null;
    }
  });

  for (const c of commits) {
    if (!laneOf.has(c.commitId)) laneOf.set(c.commitId, 0);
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

/**
 * Render a LayerFS version graph inside `container` using strict-CSP DOM/SVG APIs.
 */
export function renderLayerFsGraph({
  container,
  graph,
  activeBranchId = 'main',
  selectedDiffCommits = [],
  onSelectionChange = null,
  onRestore = null,
  onForkFromCommit = null,
  onReplayCommit = null
}) {
  if (!container) return;
  clearElement(container);

  const commits = Array.isArray(graph?.commits) ? graph.commits : [];
  const branches = Array.isArray(graph?.branches) ? graph.branches : [];

  if (commits.length === 0) {
    container.appendChild(createElement('div', {
      className: 'studio-empty-state',
      textContent: t('versions.empty')
    }));
    return;
  }

  const commitMap = new Map(commits.map((c) => [c.commitId, c]));
  const indexById = new Map(commits.map((c, i) => [c.commitId, i]));
  const { laneOf, branchBadges, maxLane } = assignLanes(commits, branches, activeBranchId);
  const activeHeadId = branches.find((b) => b.branchId === activeBranchId)?.headCommitId ?? commits[0]?.commitId;

  const svgWidth = LEFT_PAD * 2 + maxLane * LANE_SPACING + 10;
  const svgHeight = commits.length * ROW_HEIGHT;

  const svg = svgEl('svg', {
    class: 'studio-layerfs-svg',
    width: svgWidth,
    height: svgHeight,
    viewBox: `0 0 ${svgWidth} ${svgHeight}`,
    'aria-hidden': 'true'
  });

  // 1. Edges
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
      svg.appendChild(svgEl('line', {
        x1, y1, x2, y2,
        stroke: color,
        'stroke-width': '2.2',
        'stroke-linecap': 'round'
      }));
    } else {
      const midY = (y1 + y2) / 2;
      svg.appendChild(svgEl('path', {
        d: `M ${x1} ${y1} C ${x1} ${midY}, ${x2} ${midY}, ${x2} ${y2}`,
        fill: 'none',
        stroke: color,
        'stroke-width': '2.2',
        'stroke-linecap': 'round'
      }));
    }
  }

  // 2. Nodes
  for (let i = 0; i < commits.length; i++) {
    const c = commits[i];
    const lane = laneOf.get(c.commitId) ?? 0;
    const cx = LEFT_PAD + lane * LANE_SPACING;
    const cy = i * ROW_HEIGHT + ROW_HEIGHT / 2;
    const color = LANE_COLORS[lane % LANE_COLORS.length];
    const isHead = c.commitId === activeHeadId;

    if (isHead) {
      svg.appendChild(svgEl('circle', {
        cx, cy, r: '9.5',
        fill: color,
        'fill-opacity': '0.18'
      }));
    }

    if (c.isKeyframe) {
      svg.appendChild(svgEl('circle', {
        cx, cy, r: '6',
        fill: '#ffffff',
        stroke: color,
        'stroke-width': '2.4'
      }));
      svg.appendChild(svgEl('circle', { cx, cy, r: '2.8', fill: color }));
    } else {
      svg.appendChild(svgEl('circle', {
        cx, cy, r: '4.8',
        fill: '#ffffff',
        stroke: color,
        'stroke-width': '2.2'
      }));
    }
  }

  const svgHost = createElement('div', { className: 'studio-layerfs-svg-host' }, [svg]);
  const rowsHost = createElement('div', { className: 'studio-layerfs-rows' });

  commits.forEach((commit, idx) => {
    const layerNum = commits.length - idx;
    const isHead = commit.commitId === activeHeadId;
    const badges = branchBadges.get(commit.commitId) ?? [];
    const titleLabel = formatFriendlyTitle(commit.message);
    const timeLabel = formatFriendlyTime(commit.createdAtUtc);
    const layerTag = commit.isKeyframe
      ? t('versions.baseLayer')
      : t('versions.deltaLayer', { depth: Number(commit.depthFromKeyframe) || 1 });

    const checkbox = createElement('input', {
      type: 'checkbox',
      className: 'studio-commit-check',
      checked: selectedDiffCommits.includes(commit.commitId),
      title: t('versions.checkTitle'),
      dataset: { cid: commit.commitId },
      listeners: {
        click: (ev) => {
          ev.stopPropagation();
          if (checkbox.checked) {
            if (!selectedDiffCommits.includes(commit.commitId)) {
              selectedDiffCommits.push(commit.commitId);
            }
            if (selectedDiffCommits.length > 2) {
              const removed = selectedDiffCommits.shift();
              rowsHost.querySelectorAll('.studio-commit-check').forEach((box) => {
                if (box.dataset.cid === removed) box.checked = false;
              });
            }
          } else {
            const pos = selectedDiffCommits.indexOf(commit.commitId);
            if (pos >= 0) selectedDiffCommits.splice(pos, 1);
          }
          onSelectionChange?.(selectedDiffCommits.length, [...selectedDiffCommits]);
        }
      }
    });

    const titleWrap = createElement('div', { className: 'studio-layerfs-title-wrap' }, [
      checkbox,
      createElement('span', { className: 'studio-layerfs-id', textContent: `L${layerNum}` }),
      createElement('span', { className: 'studio-layerfs-title', title: titleLabel, textContent: titleLabel })
    ]);

    const badgesWrap = createElement(
      'div',
      { className: 'studio-layerfs-badges' },
      badges.map((b) => createElement('span', {
        className: `studio-branch-pill lane-${b.laneIndex}`,
        textContent: b.label
      }))
    );

    const topRow = createElement('div', { className: 'studio-layerfs-row-top' }, [titleWrap, badgesWrap]);

    const metaText = timeLabel ? `${layerTag} · ${timeLabel}` : layerTag;
    const actionsWrap = createElement('div', { className: 'studio-layerfs-actions' }, [
      createElement('button', {
        type: 'button',
        className: 'studio-layerfs-act',
        title: t('versions.replayTitle'),
        attrs: { 'aria-label': t('versions.replayTitle') },
        textContent: '▶',
        listeners: {
          click: (ev) => {
            ev.stopPropagation();
            onReplayCommit?.(commit, titleLabel);
          }
        }
      }),
      createElement('button', {
        type: 'button',
        className: 'studio-layerfs-act',
        title: t('versions.forkTitle'),
        attrs: { 'aria-label': t('versions.forkTitle') },
        textContent: '⎇',
        listeners: {
          click: (ev) => {
            ev.stopPropagation();
            onForkFromCommit?.(commit);
          }
        }
      }),
      createElement('button', {
        type: 'button',
        className: 'studio-layerfs-act is-primary',
        title: t('versions.restoreTitle'),
        textContent: t('common.restore'),
        listeners: {
          click: (ev) => {
            ev.stopPropagation();
            onRestore?.(commit, titleLabel, timeLabel);
          }
        }
      })
    ]);

    const bottomRow = createElement('div', { className: 'studio-layerfs-row-bottom' }, [
      createElement('span', { className: 'studio-layerfs-meta', textContent: metaText }),
      actionsWrap
    ]);

    const row = createElement('div', {
      className: `studio-layerfs-row${isHead ? ' is-head' : ''}`,
      dataset: { cid: commit.commitId },
      listeners: {
        mouseenter: () => {
          const chain = collectLayerChain(commit.commitId, commitMap);
          rowsHost.querySelectorAll('.studio-layerfs-row').forEach((r) => {
            r.classList.toggle('in-chain', chain.has(r.dataset.cid));
          });
        },
        mouseleave: () => {
          rowsHost.querySelectorAll('.studio-layerfs-row.in-chain').forEach((r) => {
            r.classList.remove('in-chain');
          });
        }
      }
    }, [
      createElement('div', { className: 'studio-layerfs-row-main' }, [topRow, bottomRow])
    ]);

    rowsHost.appendChild(row);
  });

  container.appendChild(createElement('div', { className: 'studio-layerfs-wrap' }, [svgHost, rowsHost]));
}
