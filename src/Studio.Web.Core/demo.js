// src/Studio.Web.Core/demo.js
// Standalone zero-build verification harness for Studio.Web.Core.

import { createStudioShell, createElement, registerMessages, applyI18nToDom, t, onLocaleChange } from './index.js';

registerMessages('zh-CN', {
  'demo.productName': '智办表格',
  'demo.canvasTitle': '2026 Q4 区域销售业绩表',
  'demo.canvasSub': '独立产品画布插槽（零遮挡浮层，底部悬浮重播胶囊与右侧 4-Tab 上下文面板）',
  'demo.colRegion': '区域',
  'demo.colQ3': 'Q3 营收',
  'demo.colQ4': 'Q4 营收',
  'demo.colGrowth': '环比增长',
  'demo.prompt1': '汇总 Q4 核心指标并标注最高增长区域',
  'demo.prompt2': '核对 D 列增长公式并补充合计行',
  'demo.replay1': '读取销售数据区域 A1:D4',
  'demo.replay2': '核对华北区增长公式 D2',
  'demo.replay3': '写入 Q3/Q4 合计公式 B5:C5',
  'demo.replay4': '保存新版本层 L3'
});

registerMessages('en-US', {
  'demo.productName': 'Sheets Studio',
  'demo.canvasTitle': '2026 Q4 Regional Sales Performance',
  'demo.canvasSub': 'Product-agnostic canvas slot (zero occluding overlays, bottom replay capsule & right 4-tab panel)',
  'demo.colRegion': 'Region',
  'demo.colQ3': 'Q3 Revenue',
  'demo.colQ4': 'Q4 Revenue',
  'demo.colGrowth': 'QoQ Growth',
  'demo.prompt1': 'Summarize Q4 KPIs and highlight top growth region',
  'demo.prompt2': 'Audit growth formulas in column D and add a Total row',
  'demo.replay1': 'Read sales range A1:D4',
  'demo.replay2': 'Verify North region formula D2',
  'demo.replay3': 'Write Q3/Q4 SUM formulas in B5:C5',
  'demo.replay4': 'Save new version layer L3'
});

const mountEl = document.getElementById('app-root');

const shell = createStudioShell({
  mountEl,
  product: {
    id: 'excel',
    nameKey: 'demo.productName',
    icon: '📊',
    tone: 'excel',
    accept: '.xlsx,.xlsm'
  },
  documents: [
    { id: 'sales-q4', title: 'Sales_Q4_2026.xlsx' },
    { id: 'budget-2027', title: 'Budget_Plan_2027.xlsx' }
  ],
  activeDocumentId: 'sales-q4',
  syncStatus: 'online',
  panelOpen: true,
  initialTab: 'assistant',
  modelConfig: {
    baseUrl: 'http://localhost:11434/v1',
    apiKey: '',
    model: 'qwen2.5:14b'
  },
  hooks: {
    onDocumentChange: (docId, doc) => {
      shell.showToast(`Switched to ${doc?.title || docId}`, 'success');
    },
    onExportClick: () => {
      shell.showToast('Export triggered', 'success');
    },
    assistant: {
      onSendMessage: (text) => {
        shell.panel.appendMessage({
          role: 'assistant',
          content: `Received: ${text}`
        });
      }
    },
    versions: {
      onReplayCommit: (_commit, title) => {
        shell.replayCapsule.loadFrames(buildReplayFrames(), { title, autoPlay: false, show: true });
      }
    },
    cursors: {
      onCursorDemo: () => {
        shell.panel.setCursors(sampleCursors);
      }
    }
  }
});

function buildReplayFrames() {
  return [
    { label: t('demo.replay1'), anchor: 'A1:D4', phase: 'reading' },
    { label: t('demo.replay2'), anchor: 'D2', phase: 'reading' },
    { label: t('demo.replay3'), anchor: 'B5:C5', phase: 'executing' },
    { label: t('demo.replay4'), anchor: 'A5:D5', phase: 'executing' }
  ];
}

// Populate Canvas Slot
const canvasEl = shell.getCanvasElement();
const canvasTitleEl = createElement('div', { className: 'demo-canvas-title', attrs: { 'data-i18n': 'demo.canvasTitle' } });
const canvasSubEl = createElement('div', { className: 'demo-canvas-sub', attrs: { 'data-i18n': 'demo.canvasSub' } });
const rows = [
  ['North', '1,240,000', '1,612,000', '+30.0%'],
  ['South', '980,000', '1,156,400', '+18.0%'],
  ['East', '1,450,000', '1,827,000', '+26.0%'],
  ['Total', '3,670,000', '4,595,400', '+25.2%']
];
const table = createElement('table', { className: 'demo-grid' }, [
  createElement('thead', {}, [
    createElement('tr', {}, [
      createElement('th', { attrs: { 'data-i18n': 'demo.colRegion' } }),
      createElement('th', { attrs: { 'data-i18n': 'demo.colQ3' } }),
      createElement('th', { attrs: { 'data-i18n': 'demo.colQ4' } }),
      createElement('th', { attrs: { 'data-i18n': 'demo.colGrowth' } })
    ])
  ]),
  createElement(
    'tbody',
    {},
    rows.map((cells, idx) => createElement(
      'tr',
      { className: idx === 3 ? 'is-highlighted' : '' },
      cells.map((cell) => createElement('td', { textContent: cell }))
    ))
  )
]);

canvasEl.appendChild(createElement('div', { className: 'demo-canvas' }, [
  createElement('div', { className: 'demo-canvas-header' }, [
    createElement('div', {}, [canvasTitleEl, canvasSubEl])
  ]),
  table
]));
applyI18nToDom(canvasEl);

// Populate Tab 1: AI Assistant
shell.panel.setQuickPrompts([
  { labelKey: 'demo.prompt1' },
  { labelKey: 'demo.prompt2' }
]);

// Populate Tab 2: Version Graph / LayerFS
const nowIso = new Date().toISOString();
shell.panel.setVersionGraph({
  branches: [
    { branchId: 'main', headCommitId: 'c3' },
    { branchId: 'forecast-v2', headCommitId: 'c2b' }
  ],
  commits: [
    { commitId: 'c3', parentCommitId: 'c2', message: 'Add Q4 Total SUM formulas', isKeyframe: false, depthFromKeyframe: 2, createdAtUtc: nowIso },
    { commitId: 'c2b', parentCommitId: 'c1', message: 'Fork: conservative Q4 forecast', isKeyframe: false, depthFromKeyframe: 1, createdAtUtc: nowIso },
    { commitId: 'c2', parentCommitId: 'c1', message: 'Audit North & East growth rates', isKeyframe: false, depthFromKeyframe: 1, createdAtUtc: nowIso },
    { commitId: 'c1', parentCommitId: null, message: 'Initial workbook', isKeyframe: true, depthFromKeyframe: 0, createdAtUtc: nowIso }
  ]
}, 'main');

// Populate Tab 3: Agent Skills
shell.panel.setSkills([
  {
    name: 'excel-financial-audit',
    description: 'Audit formula consistency, detect circular references, and summarize variance drivers.',
    apps: ['excel'],
    source: 'builtin',
    enabled: true,
    maxRounds: 12,
    content: '---\nname: excel-financial-audit\napps: [excel]\nmax_rounds: 12\n---\n1. Inspect workbook structure\n2. Audit formulas and cycles\n3. Highlight anomalies'
  },
  {
    name: 'pdf-contract-review',
    description: 'Identify high-risk clauses, annotate findings, and build a risk matrix.',
    apps: ['pdf'],
    source: 'builtin',
    enabled: true,
    maxRounds: 10,
    content: '---\nname: pdf-contract-review\napps: [pdf]\n---\nReview contract terms and flag risk clauses.'
  }
]);

// Populate Tab 4: Live Cursors
const sampleCursors = [
  { cursorId: 'agent:analyst', agentName: 'Data Analyst', anchor: 'A1:D4', phase: 'reading', statusLabel: 'Scanning Q4 sales', laneIndex: 0 },
  { cursorId: 'agent:modeler', agentName: 'Modeler', anchor: 'B5:C5', phase: 'executing', statusLabel: 'Writing SUM formulas', laneIndex: 1 },
  { cursorId: 'agent:auditor', agentName: 'Formula Auditor', anchor: 'D2:D5', phase: 'staging', statusLabel: 'Checking growth refs', laneIndex: 2 }
];
shell.panel.setCursors(sampleCursors);

// Populate Bottom Floating Replay Capsule
shell.replayCapsule.loadFrames(buildReplayFrames(), { show: true, autoPlay: false });
onLocaleChange(() => {
  const state = shell.replayCapsule.getState();
  const nextFrames = buildReplayFrames();
  shell.replayCapsule.frames = nextFrames;
  shell.replayCapsule.goToStep(state.currentIndex);
});

// Expose for automated E2E inspection
window.__studioShell = shell;
