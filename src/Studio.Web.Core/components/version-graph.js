// src/Studio.Web.Core/components/version-graph.js
// Tab 2: LayerFS Version Graph Panel (SVG swimlane DAG + Base/Delta nodes + 2-layer diff, zero inline style=)

import { el, clear } from '../core/dom.js';
import { t } from '../core/i18n.js';

const LANE_HEX = ['#4f46e5', '#059669', '#d97706', '#db2777', '#0284c7', '#7c3aed'];
const ROW_HEIGHT = 64;
const LANE_SPACING = 20;
const LEFT_PAD = 16;

function indexToColLetters(colIndex) {
  let n = colIndex + 1;
  let out = '';
  while (n > 0) {
    const rem = (n - 1) % 26;
    out = String.fromCharCode(65 + rem) + out;
    n = Math.floor((n - 1) / 26);
  }
  return out;
}

/**
 * Translates a JSON-Patch diff operation into a localized human-readable target description.
 * @param {object} op
 * @returns {{ target: string, value: any }}
 */
export function describeSemanticDiffOp(op) {
  const path = String(op?.path ?? '');
  const cellMatch = /^\/sheets\/([^/]+)\/cellData\/(\d+)\/(\d+)(?:\/(v|f))?/.exec(path);
  if (cellMatch) {
    const a1 = `${indexToColLetters(Number(cellMatch[3]))}${Number(cellMatch[2]) + 1}`;
    const prop = cellMatch[4] === 'f'
      ? t('history.diffPropFormula')
      : cellMatch[4] === 'v'
        ? t('history.diffPropValue')
        : t('history.diffPropCell');
    return { target: t('history.diffCell', { a1, prop }), value: op.value };
  }
  const slideMatch = /^\/slides\/(\d+)\/shapes\/(\d+)\/(.+)/.exec(path);
  if (slideMatch) return { target: t('history.diffSlide', { index: Number(slideMatch[1]) + 1 }), value: op.value };
  const wordMatch = /^\/blocks\/(\d+)\/(.+)/.exec(path);
  if (wordMatch) return { target: t('history.diffParagraph', { index: Number(wordMatch[1]) + 1 }), value: op.value };
  const hlMatch = /^\/highlights\/(\d+)/.exec(path);
  if (hlMatch) return { target: t('history.diffHighlight', { index: Number(hlMatch[1]) + 1 }), value: op.value };
  return { target: t('history.diffGeneric'), value: op?.value };
}

/**
 * Pure lane-assignment layout algorithm for LayerFS commit DAGs (exported for unit tests).
 * @param {Array<object>} commits
 * @param {Array<object>} branches
 * @param {string} activeBranchId
 */
export function assignVersionLanes(commits, branches, activeBranchId) {
  const commitMap = new Map(commits.map((c) => [c.commitId, c]));
  const laneOf = new Map();
  const branchBadges = new Map();

  const sortedBranches = [...branches].sort((a, b) => {
    if (a.branchId === 'main') return -1;
    if (b.branchId === 'main') return 1;
    return a.branchId.localeCompare(b.branchId);
  });

  sortedBranches.forEach((br, idx) => {
    const lane = idx;
    if (!branchBadges.has(br.headCommitId)) branchBadges.set(br.headCommitId, []);
    branchBadges.get(br.headCommitId).push({
      branchId: br.branchId,
      label: br.branchId === 'main' ? t('history.mainBadge') : br.branchId,
      laneIndex: lane % LANE_HEX.length,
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

function formatFriendlyTitle(message) {
  const msg = String(message ?? '').trim();
  if (!msg || msg === 'Initial workbook') return t('history.initLayer');
  if (msg === 'Manual checkpoint') return t('history.manualLayer');
  if (/^Import (Excel|Word|PPT|PDF) /i.test(msg)) {
    const name = msg.replace(/^Import (Excel|Word|PPT|PDF) /i, '');
    return t('history.importDoc', { name });
  }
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

export class VersionGraphPanelController {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container
   * @param {(branchId: string) => void} options.onSwitchBranch
   * @param {(fromCommitId?: string) => void} options.onForkBranch
   * @param {() => void} options.onSaveCheckpoint
   * @param {(baseCommitId: string, targetCommitId: string) => Promise<object | null>} options.onCompareCommits
   * @param {(commit: object, title: string, time: string) => void} options.onRestoreCommit
   * @param {(commit: object, title: string) => void} options.onReplayCommit
   */
  constructor(options) {
    this.container = options.container;
    this.options = options;
    this._graph = { commits: [], branches: [] };
    this._activeBranchId = 'main';
    this._selectedDiffCommits = [];
    this._lastDiff = null;

    this._build();
  }

  _build() {
    const header = el('div', { className: 'oas-panel-header' },
      el('div', { className: 'oas-panel-title-group' },
        el('div', { className: 'oas-panel-title', 'data-i18n': 'history.title', text: t('history.title') }),
        el('div', { className: 'oas-panel-sub', 'data-i18n': 'history.sub', text: t('history.sub') })
      )
    );

    this._branchSelect = el('select', {
      className: 'oas-select oas-flex-1',
      'data-i18n-title': 'history.branchTitle',
      'data-i18n-aria': 'history.branchTitle',
      title: t('history.branchTitle'),
      'aria-label': t('history.branchTitle'),
      on: {
        change: () => {
          const next = this._branchSelect.value || 'main';
          this._activeBranchId = next;
          this.options.onSwitchBranch?.(next);
        }
      }
    });

    this._btnNewBranch = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      'data-i18n': 'history.newBranch',
      'data-i18n-title': 'history.newBranch.title',
      title: t('history.newBranch.title'),
      text: t('history.newBranch'),
      on: { click: () => this.options.onForkBranch?.() }
    });

    this._btnSaveBase = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm oas-flex-1',
      'data-i18n': 'history.saveBase',
      text: t('history.saveBase'),
      on: { click: () => this.options.onSaveCheckpoint?.() }
    });

    this._btnDiff = el('button', {
      type: 'button',
      className: 'oas-btn oas-btn-soft oas-btn-sm',
      disabled: true,
      'data-i18n': 'history.diff',
      'data-i18n-title': 'history.diff.title',
      title: t('history.diff.title'),
      text: t('history.diff'),
      on: { click: () => this._runDiff() }
    });

    const toolbar = el('div', { className: 'oas-panel-toolbar' },
      el('div', { className: 'oas-panel-row' },
        el('span', { className: 'oas-mini-label', 'data-i18n': 'history.branchLabel', text: t('history.branchLabel') }),
        this._branchSelect,
        this._btnNewBranch
      ),
      el('div', { className: 'oas-panel-row' }, this._btnSaveBase, this._btnDiff)
    );

    this._diffPanel = el('div', { className: 'oas-diff-panel', hidden: true });
    this._timelineList = el('div', { className: 'oas-timeline-list' });

    clear(this.container);
    this.container.append(header, toolbar, this._diffPanel, this._timelineList);
  }

  setGraph(graph, activeBranchId = 'main') {
    this._graph = graph || { commits: [], branches: [] };
    this._activeBranchId = activeBranchId || 'main';
    this._selectedDiffCommits = [];
    this._btnDiff.disabled = true;
    this._renderBranches();
    this._renderGraph();
  }

  _renderBranches() {
    const branches = this._graph.branches ?? [];
    const ids = branches.length > 0 ? branches.map((b) => b.branchId) : [this._activeBranchId];
    if (!ids.includes(this._activeBranchId)) ids.unshift(this._activeBranchId);

    clear(this._branchSelect);
    for (const id of ids) {
      const opt = el('option', {
        value: id,
        text: id === 'main' ? t('history.mainBranch') : id
      });
      if (id === this._activeBranchId) opt.selected = true;
      this._branchSelect.appendChild(opt);
    }
  }

  _renderGraph() {
    clear(this._timelineList);
    const commits = this._graph.commits ?? [];
    const branches = this._graph.branches ?? [];

    if (commits.length === 0) {
      this._timelineList.appendChild(el('div', { className: 'oas-empty-state', text: t('history.empty') }));
      return;
    }

    const commitMap = new Map(commits.map((c) => [c.commitId, c]));
    const indexById = new Map(commits.map((c, i) => [c.commitId, i]));
    const { laneOf, branchBadges, maxLane } = assignVersionLanes(commits, branches, this._activeBranchId);
    const activeHeadId = branches.find((b) => b.branchId === this._activeBranchId)?.headCommitId ?? commits[0]?.commitId;

    const svgWidth = LEFT_PAD * 2 + maxLane * LANE_SPACING + 12;
    const svgHeight = commits.length * ROW_HEIGHT;

    const svgNS = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(svgNS, 'svg');
    svg.setAttribute('class', 'oas-layerfs-svg');
    svg.setAttribute('width', String(svgWidth));
    svg.setAttribute('height', String(svgHeight));
    svg.setAttribute('viewBox', `0 0 ${svgWidth} ${svgHeight}`);
    svg.setAttribute('aria-hidden', 'true');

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
      const stroke = LANE_HEX[cLane % LANE_HEX.length];

      if (x1 === x2) {
        const line = document.createElementNS(svgNS, 'line');
        line.setAttribute('x1', String(x1));
        line.setAttribute('y1', String(y1));
        line.setAttribute('x2', String(x2));
        line.setAttribute('y2', String(y2));
        line.setAttribute('stroke', stroke);
        line.setAttribute('stroke-width', '2.2');
        line.setAttribute('stroke-linecap', 'round');
        svg.appendChild(line);
      } else {
        const midY = (y1 + y2) / 2;
        const path = document.createElementNS(svgNS, 'path');
        path.setAttribute('d', `M ${x1} ${y1} C ${x1} ${midY}, ${x2} ${midY}, ${x2} ${y2}`);
        path.setAttribute('fill', 'none');
        path.setAttribute('stroke', stroke);
        path.setAttribute('stroke-width', '2.2');
        path.setAttribute('stroke-linecap', 'round');
        svg.appendChild(path);
      }
    }

    // 2. Nodes
    for (let i = 0; i < commits.length; i++) {
      const c = commits[i];
      const lane = laneOf.get(c.commitId) ?? 0;
      const cx = LEFT_PAD + lane * LANE_SPACING;
      const cy = i * ROW_HEIGHT + ROW_HEIGHT / 2;
      const color = LANE_HEX[lane % LANE_HEX.length];
      const isHead = c.commitId === activeHeadId;

      if (isHead) {
        const halo = document.createElementNS(svgNS, 'circle');
        halo.setAttribute('cx', String(cx));
        halo.setAttribute('cy', String(cy));
        halo.setAttribute('r', '10');
        halo.setAttribute('fill', color);
        halo.setAttribute('fill-opacity', '0.18');
        svg.appendChild(halo);
      }

      const outer = document.createElementNS(svgNS, 'circle');
      outer.setAttribute('cx', String(cx));
      outer.setAttribute('cy', String(cy));
      outer.setAttribute('r', c.isKeyframe ? '6.5' : '5');
      outer.setAttribute('fill', '#ffffff');
      outer.setAttribute('stroke', color);
      outer.setAttribute('stroke-width', c.isKeyframe ? '2.5' : '2.2');
      svg.appendChild(outer);

      if (c.isKeyframe) {
        const inner = document.createElementNS(svgNS, 'circle');
        inner.setAttribute('cx', String(cx));
        inner.setAttribute('cy', String(cy));
        inner.setAttribute('r', '3');
        inner.setAttribute('fill', color);
        svg.appendChild(inner);
      }
    }

    const svgHost = el('div', { className: 'oas-layerfs-svg-host' }, svg);
    const rowsHost = el('div', { className: 'oas-layerfs-rows' });

    commits.forEach((commit, idx) => {
      const layerNum = commits.length - idx;
      const isHead = commit.commitId === activeHeadId;
      const badges = branchBadges.get(commit.commitId) ?? [];
      const titleLabel = formatFriendlyTitle(commit.message);
      const timeLabel = formatFriendlyTime(commit.createdAtUtc);
      const layerTag = commit.isKeyframe
        ? t('history.baseLayer')
        : t('history.deltaLayer', { depth: Number(commit.depthFromKeyframe) || 1 });

      const chk = el('input', {
        type: 'checkbox',
        className: 'oas-commit-check',
        dataset: { cid: commit.commitId },
        title: t('history.checkTitle'),
        'aria-label': t('history.checkTitle'),
        on: {
          click: (e) => {
            e.stopPropagation();
            if (chk.checked) {
              this._selectedDiffCommits.push(commit.commitId);
              if (this._selectedDiffCommits.length > 2) {
                const removed = this._selectedDiffCommits.shift();
                const oldBox = rowsHost.querySelector(`.oas-commit-check[data-cid="${CSS.escape(removed)}"]`);
                if (oldBox) oldBox.checked = false;
              }
            } else {
              const i = this._selectedDiffCommits.indexOf(commit.commitId);
              if (i >= 0) this._selectedDiffCommits.splice(i, 1);
            }
            this._btnDiff.disabled = this._selectedDiffCommits.length !== 2;
          }
        }
      });

      const badgeNodes = badges.map((b) => el('span', {
        className: `oas-branch-pill lane-${b.laneIndex}`,
        text: b.label
      }));

      const row = el('div', {
        className: `oas-layerfs-row${isHead ? ' is-head' : ''}`,
        dataset: { cid: commit.commitId },
        on: {
          mouseenter: () => {
            const chain = collectLayerChain(commit.commitId, commitMap);
            rowsHost.querySelectorAll('.oas-layerfs-row').forEach((r) => {
              r.classList.toggle('in-chain', chain.has(r.dataset.cid));
            });
          },
          mouseleave: () => {
            rowsHost.querySelectorAll('.oas-layerfs-row.in-chain').forEach((r) => r.classList.remove('in-chain'));
          }
        }
      },
        el('div', { className: 'oas-layerfs-row-main' },
          el('div', { className: 'oas-layerfs-row-top' },
            el('div', { className: 'oas-layerfs-title-wrap' },
              chk,
              el('span', { className: 'oas-layerfs-layer-id', text: `L${layerNum}` }),
              el('span', { className: 'oas-layerfs-title', title: titleLabel, text: titleLabel })
            ),
            el('div', { className: 'oas-layerfs-badges' }, ...badgeNodes)
          ),
          el('div', { className: 'oas-layerfs-row-bottom' },
            el('span', { className: 'oas-layerfs-meta', text: `${layerTag} · ${timeLabel}` }),
            el('div', { className: 'oas-layerfs-actions' },
              el('button', {
                type: 'button',
                className: 'oas-btn oas-btn-sm',
                title: t('history.replayTitle'),
                'aria-label': t('history.replayTitle'),
                text: '▶',
                on: { click: (e) => { e.stopPropagation(); this.options.onReplayCommit?.(commit, titleLabel); } }
              }),
              el('button', {
                type: 'button',
                className: 'oas-btn oas-btn-sm',
                title: t('history.forkTitle'),
                'aria-label': t('history.forkTitle'),
                text: '⎇',
                on: { click: (e) => { e.stopPropagation(); this.options.onForkBranch?.(commit.commitId); } }
              }),
              el('button', {
                type: 'button',
                className: 'oas-btn oas-btn-soft oas-btn-sm',
                title: t('history.restoreTitle'),
                text: t('common.restore'),
                on: { click: (e) => { e.stopPropagation(); this.options.onRestoreCommit?.(commit, titleLabel, timeLabel); } }
              })
            )
          )
        )
      );

      rowsHost.appendChild(row);
    });

    this._timelineList.appendChild(el('div', { className: 'oas-layerfs-wrap' }, svgHost, rowsHost));
  }

  async _runDiff() {
    if (this._selectedDiffCommits.length !== 2) return;
    const [c1, c2] = this._selectedDiffCommits;
    const diff = await this.options.onCompareCommits?.(c2, c1);
    if (!diff) return;
    this._lastDiff = diff;
    this._renderDiff(diff);
  }

  _renderDiff(diff) {
    clear(this._diffPanel);
    this._diffPanel.hidden = false;

    const header = el('div', { className: 'oas-diff-header' },
      el('strong', { text: t('history.diffTitle', { count: diff.changeCount ?? diff.ops?.length ?? 0 }) }),
      el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-icon oas-btn-sm',
        'aria-label': t('common.close'),
        text: '✕',
        on: {
          click: () => {
            this._diffPanel.hidden = true;
            this._lastDiff = null;
          }
        }
      })
    );
    this._diffPanel.appendChild(header);

    if (!diff.ops || diff.ops.length === 0) {
      this._diffPanel.appendChild(el('div', { className: 'oas-panel-sub', text: t('history.diffEmpty') }));
      return;
    }

    for (const op of diff.ops.slice(0, 30)) {
      const desc = describeSemanticDiffOp(op);
      const cls = op.op === 'add' ? 'is-add' : op.op === 'remove' ? 'is-remove' : 'is-replace';
      const opLabel = op.op === 'add' ? t('history.diffAdd') : op.op === 'remove' ? t('history.diffRemove') : t('history.diffReplace');
      const valStr = op.value === undefined ? '' : typeof op.value === 'object' ? JSON.stringify(op.value) : String(op.value);

      const item = el('div', { className: 'oas-diff-item' },
        el('div', null,
          el('span', { className: `oas-diff-badge ${cls}`, text: opLabel }),
          el('strong', { text: desc.target })
        ),
        valStr ? el('div', { className: 'oas-diff-val', text: valStr.slice(0, 140) }) : null
      );
      this._diffPanel.appendChild(item);
    }
  }

  refreshLocale() {
    this._renderBranches();
    this._renderGraph();
    if (this._lastDiff && !this._diffPanel.hidden) {
      this._renderDiff(this._lastDiff);
    }
  }
}
