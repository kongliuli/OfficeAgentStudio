// src/Studio.Web.Core/demo.js
// Standalone Strict-CSP Demo showcasing Studio.Web.Core with a Mock WordAgent Modality Adapter

import {
  mountStudioShell,
  registerMessages,
  t,
  el,
  clear
} from './index.js';

// Register modality-specific translations via registerMessages()
registerMessages({
  'zh-CN': {
    'demo.toolbar.title': 'WordDeepEngine 修订视图（模拟适配器）',
    'demo.toolbar.badge': 'v2.1.0 · 48 MCP Tools · 13 Skills',
    'demo.toolbar.triggerApproval': '模拟审批横幅',
    'demo.doc.h1': '2026 Q4 业务经营分析报告',
    'demo.doc.p1': '本季度整体营收同比增长 28.4%，其中企业级 AI 办公套件成为核心增长引擎，客户续约率达到 94.2%。',
    'demo.doc.h2': '一、核心产品拆分进展',
    'demo.doc.p2': '四个独立产品线（ExcelAgent、WordAgent、PdfAgent、PptAgent）已统一复用 Studio.Web.Core 零构建前端内核，实现严格 CSP 合规与无遮挡上下文工作台。',
    'demo.doc.revOld': '传统浮层抽屉',
    'demo.doc.revNew': '右侧停靠四标签上下文面板',
    'demo.doc.p3': '通过采用底部浮动回放胶囊与实时双语订阅机制，文档工具栏不再被遮挡，任意语言切换可即时同步全部面板。'
  },
  'en-US': {
    'demo.toolbar.title': 'WordDeepEngine Revision View (Mock Adapter)',
    'demo.toolbar.badge': 'v2.1.0 · 48 MCP Tools · 13 Skills',
    'demo.toolbar.triggerApproval': 'Mock Approval',
    'demo.doc.h1': '2026 Q4 Business Performance Report',
    'demo.doc.p1': 'Quarterly revenue grew 28.4% YoY, led by the enterprise AI office suite with a 94.2% net retention rate.',
    'demo.doc.h2': '1. Four-Product Split Architecture',
    'demo.doc.p2': 'ExcelAgent, WordAgent, PdfAgent, and PptAgent now share the zero-build Studio.Web.Core frontend with strict CSP compliance and a non-occluding contextual shell.',
    'demo.doc.revOld': 'legacy floating drawers',
    'demo.doc.revNew': 'unified right-docked 4-tab contextual panel',
    'demo.doc.p3': 'With the bottom floating replay capsule and live bilingual pub-sub, viewer toolbars remain unobstructed and all panels update instantaneously.'
  }
});

// 13 built-in v2.1.0 Skills mock dataset
const MOCK_SKILLS = [
  { name: 'word-contract-review', source: 'builtin', enabled: true, quickTrigger: true, mcpExposed: true, editable: false, metadata: { name: 'word-contract-review', description: 'Review contracts with native Track Changes and risk comments', apps: ['word'], maxRounds: 8 }, references: ['references/clause-checklist.md'] },
  { name: 'word-executive-polish', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'word-executive-polish', description: 'Polish executive reports while preserving OOXML formatting', apps: ['word'], maxRounds: 6 }, references: [] },
  { name: 'word-markdown-sync', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'word-markdown-sync', description: 'Export and reconcile structured Markdown with .docx headings', apps: ['word'], maxRounds: 5 }, references: [] },
  { name: 'excel-financial-model', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'excel-financial-model', description: 'Build 3-statement financial models with formula audit', apps: ['excel'], maxRounds: 10 }, references: ['references/formula-rules.md'] },
  { name: 'excel-formula-repair', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'excel-formula-repair', description: 'Detect #REF!/#DIV/0! errors and trace dependency graphs', apps: ['excel'], maxRounds: 8 }, references: [] },
  { name: 'excel-kpi-dashboard', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'excel-kpi-dashboard', description: 'Generate KPI summary tables and variance formulas', apps: ['excel'], maxRounds: 8 }, references: [] },
  { name: 'pdf-risk-extractor', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'pdf-risk-extractor', description: 'Extract financial disclosures and highlight risk passages', apps: ['pdf'], maxRounds: 6 }, references: [] },
  { name: 'pdf-hidden-text-guard', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'pdf-hidden-text-guard', description: 'Audit PDFs for prompt-injection hidden text overlays', apps: ['pdf'], maxRounds: 4 }, references: [] },
  { name: 'pdf-outline-digest', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'pdf-outline-digest', description: 'Synthesize multi-page PDF outlines with page citations', apps: ['pdf'], maxRounds: 6 }, references: [] },
  { name: 'ppt-layout-audit', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'ppt-layout-audit', description: 'Check slides for text overflow and overlapping shapes', apps: ['ppt'], maxRounds: 6 }, references: ['references/grid-spec.md'] },
  { name: 'ppt-speaker-notes', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'ppt-speaker-notes', description: 'Draft concise speaker notes aligned with slide visuals', apps: ['ppt'], maxRounds: 5 }, references: [] },
  { name: 'ppt-slide-clone-flow', source: 'builtin', enabled: true, quickTrigger: false, mcpExposed: true, editable: false, metadata: { name: 'ppt-slide-clone-flow', description: 'Clone template slides and populate structured KPI cards', apps: ['ppt'], maxRounds: 8 }, references: [] },
  { name: 'studio-layerfs-release', source: 'workspace', enabled: true, quickTrigger: true, mcpExposed: true, editable: true, metadata: { name: 'studio-layerfs-release', description: 'Checkpoint LayerFS base layers and summarize diffs across branches', apps: ['excel', 'word', 'pdf', 'ppt'], maxRounds: 4 }, references: [] }
];

function createMockApiClient() {
  const now = Date.now();
  const commits = [
    { commitId: 'c-04', parentCommitId: 'c-03', message: 'Refine Q4 executive summary with Track Changes', isKeyframe: false, depthFromKeyframe: 2, createdAtUtc: new Date(now - 120000).toISOString() },
    { commitId: 'c-03', parentCommitId: 'c-01', message: 'Add 4-product architecture section', isKeyframe: false, depthFromKeyframe: 1, createdAtUtc: new Date(now - 480000).toISOString() },
    { commitId: 'c-02', parentCommitId: 'c-01', message: 'Alternative legal phrasing branch', isKeyframe: false, depthFromKeyframe: 1, createdAtUtc: new Date(now - 300000).toISOString() },
    { commitId: 'c-01', parentCommitId: null, message: 'Initial workbook', isKeyframe: true, depthFromKeyframe: 0, createdAtUtc: new Date(now - 900000).toISOString() }
  ];
  const branches = [
    { branchId: 'main', headCommitId: 'c-04' },
    { branchId: 'review-v2', headCommitId: 'c-02' }
  ];
  let approvals = [];
  let skills = MOCK_SKILLS.map((s) => ({ ...s }));

  return {
    allowAnonymousChat: true,
    async setActiveKinds() { return { ok: true }; },
    async listDocuments() {
      return {
        documents: [
          { documentId: 'report-q4-01', kind: 'word', displayName: 'Q4_Business_Report.docx', readOnlyLocked: false },
          { documentId: 'contract-msa-02', kind: 'word', displayName: 'MSA_Contract_Review.docx', readOnlyLocked: true }
        ]
      };
    },
    async getGitGraph() {
      return { commits: [...commits], branches: [...branches] };
    },
    async getGitDiff() {
      return {
        changeCount: 2,
        ops: [
          { op: 'replace', path: '/blocks/1/text', value: 'Unified right-docked 4-tab contextual panel' },
          { op: 'add', path: '/blocks/2/comment', value: 'Verified CSP style-src self compliance' }
        ]
      };
    },
    async getGitSnapshot() { return { snapshotJson: '{}' }; },
    async rollbackGit() { return { ok: true }; },
    async createGitBranch({ newBranchId, fromCommitId }) {
      branches.push({ branchId: newBranchId, headCommitId: fromCommitId || commits[0].commitId });
      return { ok: true };
    },
    async createGitCheckpoint({ message }) {
      const id = `c-0${commits.length + 1}`;
      commits.unshift({
        commitId: id,
        parentCommitId: commits[0]?.commitId || null,
        message: message || 'Manual checkpoint',
        isKeyframe: true,
        depthFromKeyframe: 0,
        createdAtUtc: new Date().toISOString()
      });
      branches[0].headCommitId = id;
      return { ok: true };
    },
    async listSkills({ appKind = '' } = {}) {
      const filtered = appKind
        ? skills.filter((s) => (s.metadata?.apps || []).includes(appKind))
        : skills;
      return { skills: filtered };
    },
    async loadSkill(name, referencePath = '') {
      const found = skills.find((s) => s.name === name);
      const body = found?.body || `# ${name}\n\n${found?.metadata?.description || ''}\n\n1. Inspect active document context.\n2. Apply structured edits with live cursor presence.\n3. Record LayerFS delta commit.`;
      return {
        name,
        source: found?.source || 'builtin',
        metadata: found?.metadata || {},
        body,
        editable: Boolean(found?.editable),
        enabled: found?.enabled !== false,
        quickTrigger: Boolean(found?.quickTrigger),
        mcpExposed: found?.mcpExposed !== false,
        truncated: false,
        content: referencePath
          ? `# ${referencePath}\n\nReference checklist for ${name}.\n- Verify strict CSP\n- Verify LayerFS snapshot`
          : `---\nname: ${name}\napps: [${(found?.metadata?.apps || []).join(', ')}]\nmax_rounds: ${found?.metadata?.maxRounds || 8}\n---\n\n${body}`
      };
    },
    async createSkill(payload) {
      const entry = {
        name: payload.name,
        source: 'workspace',
        enabled: payload.enabled !== false,
        quickTrigger: Boolean(payload.quickTrigger),
        mcpExposed: payload.mcpExposed !== false,
        editable: true,
        body: payload.body || '',
        metadata: {
          name: payload.name,
          description: payload.description || '',
          apps: Array.isArray(payload.apps) ? payload.apps : ['word'],
          triggers: Array.isArray(payload.triggers) ? payload.triggers : [],
          recommendedTools: Array.isArray(payload.recommendedTools) ? payload.recommendedTools : [],
          maxRounds: payload.maxRounds || 8
        },
        references: []
      };
      skills = [entry, ...skills.filter((s) => s.name !== payload.name)];
      return entry;
    },
    async updateSkill(name, payload) {
      skills = skills.map((s) => (s.name === name ? {
        ...s,
        body: payload.body ?? s.body,
        quickTrigger: payload.quickTrigger ?? s.quickTrigger,
        mcpExposed: payload.mcpExposed ?? s.mcpExposed,
        metadata: {
          ...s.metadata,
          description: payload.description ?? s.metadata.description,
          apps: payload.apps ?? s.metadata.apps,
          triggers: payload.triggers ?? s.metadata.triggers,
          recommendedTools: payload.recommendedTools ?? s.metadata.recommendedTools,
          maxRounds: payload.maxRounds ?? s.metadata.maxRounds
        }
      } : s));
      return skills.find((s) => s.name === name);
    },
    async deleteSkill(name) {
      skills = skills.filter((s) => s.name !== name);
      return { deleted: true, name };
    },
    async toggleSkill(name, enabled) {
      skills = skills.map((s) => (s.name === name ? { ...s, enabled: Boolean(enabled) } : s));
      return skills.find((s) => s.name === name);
    },
    async updateSkillConfig(name, config) {
      skills = skills.map((s) => (s.name === name ? {
        ...s,
        ...(typeof config.enabled === 'boolean' ? { enabled: config.enabled } : {}),
        ...(typeof config.quickTrigger === 'boolean' ? { quickTrigger: config.quickTrigger } : {}),
        ...(typeof config.mcpExposed === 'boolean' ? { mcpExposed: config.mcpExposed } : {})
      } : s));
      return skills.find((s) => s.name === name);
    },
    async importSkill({ name, markdownContent }) {
      const entry = {
        name,
        source: 'workspace',
        enabled: true,
        quickTrigger: false,
        mcpExposed: true,
        editable: true,
        body: markdownContent,
        metadata: { name, description: markdownContent.slice(0, 72), apps: ['word'], maxRounds: 6 },
        references: []
      };
      skills = [entry, ...skills];
      return entry;
    },
    async listApprovals() {
      return { tickets: [...approvals] };
    },
    async decideApproval(approvalId) {
      approvals = approvals.filter((a) => a.approvalId !== approvalId);
      return { ok: true };
    },
    async triggerMockApproval(summary) {
      approvals = [{ approvalId: `apr-${Date.now()}`, summary }];
    },
    async listCursors() { return { cursors: [] }; },
    async upsertCursors() { return { ok: true }; },
    async clearCursors() { return { ok: true }; },
    async sendChat({ messages }) {
      const last = messages[messages.length - 1]?.content || '';
      return {
        reply: `**Simulated Reply**\n\nProcessed request: \`${last}\`\n\n- Updated paragraph with Track Changes\n- Saved LayerFS delta commit`,
        steps: [
          { friendlyLabel: t('replay.demo.step1'), phase: 'reading', targetAnchor: 'sec-1', status: 'done' },
          { friendlyLabel: t('replay.demo.step3'), phase: 'executing', targetAnchor: 'sec-3', status: 'done' }
        ]
      };
    },
    async sendChatStream({ messages }, handlers = {}) {
      const wait = (ms) => new Promise((r) => setTimeout(r, ms));
      const last = messages[messages.length - 1]?.content || '';
      handlers.onThinking?.({ type: 'thinking', round: 1, message: t('chat.streamingThinking') });
      await wait(60);
      handlers.onToolStart?.({
        type: 'tool_start',
        callId: 'call-1',
        toolName: 'word_inspect_outline',
        friendlyLabel: t('replay.demo.step1'),
        argsSummary: 'document_id=report-q4-01',
        targetAnchor: 'sec-1',
        phase: 'reading'
      });
      handlers.onCanvasMotion?.({
        type: 'canvas_motion',
        toolName: 'word_inspect_outline',
        friendlyLabel: t('replay.demo.step1'),
        phase: 'reading',
        status: 'running',
        targetAnchor: 'sec-1'
      });
      await wait(80);
      const step1 = {
        callId: 'call-1',
        toolName: 'word_inspect_outline',
        friendlyLabel: t('replay.demo.step1'),
        status: 'done',
        phase: 'reading',
        targetAnchor: 'sec-1'
      };
      handlers.onToolComplete?.({ type: 'tool_complete', ...step1 });
      handlers.onToolStart?.({
        type: 'tool_start',
        callId: 'call-2',
        toolName: 'word_propose_edit',
        friendlyLabel: t('replay.demo.step3'),
        argsSummary: 'block_id=sec-3',
        targetAnchor: 'sec-3',
        phase: 'executing'
      });
      handlers.onCanvasMotion?.({
        type: 'canvas_motion',
        toolName: 'word_propose_edit',
        friendlyLabel: t('replay.demo.step3'),
        phase: 'executing',
        status: 'running',
        targetAnchor: 'sec-3'
      });
      await wait(80);
      const step2 = {
        callId: 'call-2',
        toolName: 'word_propose_edit',
        friendlyLabel: t('replay.demo.step3'),
        status: 'done',
        phase: 'executing',
        targetAnchor: 'sec-3'
      };
      handlers.onToolComplete?.({ type: 'tool_complete', ...step2 });
      const chunks = [
        '**SSE Live Reply**\n\n',
        `Processed request: \`${last}\`\n\n`,
        '- Synced live canvas motion\n- Saved LayerFS delta commit'
      ];
      for (const delta of chunks) {
        handlers.onTextDelta?.({ type: 'text_delta', delta });
        await wait(40);
      }
      const resp = { reply: chunks.join(''), steps: [step1, step2] };
      handlers.onDone?.(resp);
      return resp;
    }
  };
}

const mockApi = createMockApiClient();
let shellRef = null;
let canvasContainer = null;
let focusedBlockId = null;

function renderMockCanvas() {
  if (!canvasContainer) return;
  clear(canvasContainer);

  const toolbar = el('div', { className: 'demo-viewer-toolbar' },
    el('div', { className: 'demo-toolbar-group' },
      el('span', { className: 'demo-toolbar-title', text: t('demo.toolbar.title') }),
      el('span', { className: 'demo-pill', text: t('demo.toolbar.badge') })
    ),
    el('div', { className: 'demo-toolbar-group' },
      el('button', {
        type: 'button',
        className: 'oas-btn oas-btn-soft oas-btn-sm',
        text: t('demo.toolbar.triggerApproval'),
        on: {
          click: async () => {
            await mockApi.triggerMockApproval('Accept 2 Tracked Changes in Q4_Business_Report.docx');
            await shellRef?.refreshApprovals();
          }
        }
      })
    )
  );

  const blocks = [
    el('div', {
      className: `demo-block demo-block-h1${focusedBlockId === 'sec-1' ? ' is-focused' : ''}`,
      dataset: { anchorId: 'sec-1' },
      text: t('demo.doc.h1')
    }),
    el('div', {
      className: `demo-block demo-block-p${focusedBlockId === 'sec-2' ? ' is-focused' : ''}`,
      dataset: { anchorId: 'sec-2' },
      text: t('demo.doc.p1')
    }),
    el('div', {
      className: `demo-block demo-block-h2${focusedBlockId === 'sec-3' ? ' is-focused' : ''}`,
      dataset: { anchorId: 'sec-3' },
      text: t('demo.doc.h2')
    }),
    el('div', {
      className: `demo-block demo-block-p${focusedBlockId === 'sec-4' ? ' is-focused' : ''}`,
      dataset: { anchorId: 'sec-4' }
    },
      document.createTextNode(`${t('demo.doc.p2')} `),
      el('del', { className: 'demo-rev-del', text: t('demo.doc.revOld') }),
      document.createTextNode(' → '),
      el('ins', { className: 'demo-rev-ins', text: t('demo.doc.revNew') }),
      document.createTextNode(`. ${t('demo.doc.p3')}`)
    )
  ];

  canvasContainer.appendChild(
    el('div', { className: 'demo-canvas' },
      toolbar,
      el('div', { className: 'demo-page-scroll' },
        el('article', { className: 'demo-doc-paper' }, ...blocks)
      )
    )
  );
}

const mockWordAdapter = {
  kind: 'word',
  mount(container) {
    canvasContainer = container;
    renderMockCanvas();
  },
  unmount() {
    canvasContainer = null;
  },
  jumpToAnchor(anchor) {
    focusedBlockId = anchor;
    renderMockCanvas();
  },
  onLocaleChange() {
    renderMockCanvas();
  }
};

shellRef = mountStudioShell({
  container: document.getElementById('studio-root'),
  adapter: mockWordAdapter,
  apiClient: mockApi,
  enableRealtime: false
});

// Expose handle on window for automated headless verification
window.__STUDIO_DEMO__ = { shell: shellRef, mockApi };
