// src/Studio.Web.Core/i18n.js
// Zero-dependency bilingual internationalization module (zh-CN / en-US) for Studio.Web.Core.
// Product-agnostic: independent apps can extend messages via registerMessages().

const STORAGE_KEY = 'oas.locale.v1';
const SUPPORTED = ['zh-CN', 'en-US'];

const MESSAGES = {
  'zh-CN': {
    // Common
    'common.close': '关闭',
    'common.cancel': '取消',
    'common.save': '保存',
    'common.restore': '恢复',
    'common.refresh': '刷新',
    'common.clear': '清除',
    'common.items': '{count} 项',

    // Language
    'lang.label': '界面语言',
    'lang.zhCN': '简体中文',
    'lang.enUS': 'English',
    'lang.toggle': 'EN',
    'lang.toggle.title': '切换为 English',

    // Minimal 48px Topbar
    'topbar.defaultProduct': '智办工作台',
    'topbar.doc.title': '切换当前文档',
    'topbar.doc.empty': '未选择文档',
    'topbar.sync.title': '实时同步状态',
    'topbar.sync.connecting': '连接中',
    'topbar.sync.online': '已同步',
    'topbar.sync.reconnecting': '重连中',
    'topbar.sync.offline': '离线',
    'topbar.import': '导入',
    'topbar.import.title': '导入本地文件',
    'topbar.export': '导出',
    'topbar.export.title': '导出当前文件',
    'topbar.settings': '设置',
    'topbar.settings.title': '应用设置与语言切换',
    'topbar.panel': 'AI 面板',
    'topbar.panel.title': '展开或收起右侧上下文面板',

    // Unified Right-Side 4-Tab Contextual Panel
    'panel.ariaLabel': '上下文协作面板',
    'panel.tabs.ariaLabel': '功能标签页',
    'panel.tab.assistant': 'AI 助手',
    'panel.tab.versions': '版本线',
    'panel.tab.skills': '技能',
    'panel.tab.cursors': '动态光标',

    // Tab 1: AI Assistant
    'assistant.title': 'AI 助手',
    'assistant.ready': '准备就绪',
    'assistant.focus': '当前专注：{doc}',
    'assistant.configModel': '配置模型',
    'assistant.configModel.title': '配置 AI 模型接口',
    'assistant.clear.title': '开启新对话',
    'assistant.pendingTitle': '待您确认的操作',
    'assistant.allow': '允许执行',
    'assistant.reject': '拒绝',
    'assistant.welcomeTitle': '{product} · AI 助手',
    'assistant.welcomeSub': '专注当前文档，用自然语言吩咐我分析、修改或审校内容，操作过程支持可视化重播与版本溯源。',
    'assistant.inputPlaceholder': '告诉我你想做什么，例如：总结要点或修改内容…',
    'assistant.send.title': '发送（Enter）',
    'assistant.hint': '按 Enter 发送 · 每次 AI 操作自动录制重播并生成版本层',

    // Tab 2: Version Graph / LayerFS
    'versions.title': '分层版本线',
    'versions.sub': '类 LayerFS 增量叠层 · 支持分叉、重播与恢复',
    'versions.branchLabel': '轨道',
    'versions.branchTitle': '切换版本轨道',
    'versions.mainBadge': '主方案',
    'versions.newBranch': '+ 新分叉',
    'versions.newBranch.title': '从当前最新层分叉新轨道',
    'versions.saveBase': '保存基础层',
    'versions.diff': '对比选中层',
    'versions.diff.title': '勾选两个层后对比差异',
    'versions.empty': '暂无版本层记录。每次编辑或保存基础层后，这里会呈现分层拓扑线。',
    'versions.baseLayer': '基础层',
    'versions.deltaLayer': '叠加层 +{depth}',
    'versions.checkTitle': '勾选两层对比差异',
    'versions.replayTitle': '重播此层变更动画',
    'versions.forkTitle': '从此层分叉新方案',
    'versions.restoreTitle': '恢复到此层',
    'versions.justNow': '刚刚',
    'versions.minsAgo': '{n} 分钟前',
    'versions.initLayer': '初始基础层',
    'versions.manualLayer': '手动保存版本层',

    // Tab 3: Agent Skills
    'skills.title': 'Agent 技能',
    'skills.sub': '按需加载 SKILL.md 流程与参考资料',
    'skills.filterCurrent': '当前应用',
    'skills.filterAll': '全部',
    'skills.importToggle': '导入',
    'skills.importNamePlaceholder': '技能标识，如 my-sop',
    'skills.importContentPlaceholder': '粘贴包含 YAML Frontmatter 的 SKILL.md 内容…',
    'skills.importSubmit': '保存技能',
    'skills.empty': '暂无匹配技能',
    'skills.enabled': '已启用',
    'skills.disabled': '已禁用',
    'skills.sourceBuiltin': '内置',
    'skills.sourceWorkspace': '工作区',
    'skills.sourceExternal': '外部',
    'skills.rounds': '轮次上限 {count}',
    'skills.useInChat': '插入对话',
    'skills.previewTitle': '技能预览',
    'skills.previewPlaceholder': '点击任意技能查看 SKILL.md 说明。',

    // Tab 4: Live Cursors / Multi-Cursor Presence
    'cursors.title': '动态光标',
    'cursors.sub': '并发 Agent 选区高亮与跟随',
    'cursors.hide': '隐藏叠加',
    'cursors.show': '显示叠加',
    'cursors.demo': '多光标演示',
    'cursors.clear': '清除全部',
    'cursors.empty': '当前暂无活跃光标。外部 MCP Agent 或 AI 执行任务时将在此实时呈现。',
    'cursors.follow': '跟随',
    'cursors.following': '跟随中',
    'cursors.phase.reading': '读取',
    'cursors.phase.staging': '规划',
    'cursors.phase.executing': '写入',
    'cursors.phase.error': '告警',

    // Bottom Floating Replay Capsule
    'replay.ariaLabel': 'AI 操作重播控制条',
    'replay.defaultTitle': 'AI 操作重播',
    'replay.play': '播放',
    'replay.pause': '暂停',
    'replay.prev': '上一步',
    'replay.next': '下一步',
    'replay.speedTitle': '切换重播倍速',
    'replay.scrubberLabel': '重播进度',
    'replay.collapse': '收起',
    'replay.expand': '展开重播',
    'replay.dismiss': '关闭重播条',
    'replay.stepFallback': '执行步骤',
    'replay.empty': '暂无可重播步骤',
    'replay.done': '重播完成',

    // Settings Modal
    'settings.title': '设置',
    'settings.sub': '切换界面语言或配置兼容 OpenAI 接口的模型服务',
    'settings.modelSection': 'AI 模型接口',
    'settings.preset.ollama': 'Ollama 本地',
    'settings.preset.deepseek': 'DeepSeek',
    'settings.preset.openai': 'OpenAI',
    'settings.preset.siliconflow': '硅基流动',
    'settings.baseUrl': '接口地址（Base URL）',
    'settings.baseUrl.ph': '例如 http://localhost:11434/v1 或 https://api.openai.com/v1',
    'settings.apiKey': 'API Key（本地 Ollama 可留空）',
    'settings.model': '模型名称（Model）',
    'settings.model.ph': '例如 qwen2.5:14b / deepseek-chat / gpt-4o',
    'settings.localNote': '配置仅保存在当前浏览器本地',
    'settings.save': '保存设置'
  },

  'en-US': {
    // Common
    'common.close': 'Close',
    'common.cancel': 'Cancel',
    'common.save': 'Save',
    'common.restore': 'Restore',
    'common.refresh': 'Refresh',
    'common.clear': 'Clear',
    'common.items': '{count} items',

    // Language
    'lang.label': 'Language',
    'lang.zhCN': '简体中文',
    'lang.enUS': 'English',
    'lang.toggle': '中文',
    'lang.toggle.title': 'Switch to 简体中文',

    // Minimal 48px Topbar
    'topbar.defaultProduct': 'Studio Workspace',
    'topbar.doc.title': 'Switch active document',
    'topbar.doc.empty': 'No document selected',
    'topbar.sync.title': 'Live sync status',
    'topbar.sync.connecting': 'Connecting',
    'topbar.sync.online': 'Synced',
    'topbar.sync.reconnecting': 'Reconnecting',
    'topbar.sync.offline': 'Offline',
    'topbar.import': 'Import',
    'topbar.import.title': 'Import local file',
    'topbar.export': 'Export',
    'topbar.export.title': 'Export current document',
    'topbar.settings': 'Settings',
    'topbar.settings.title': 'Settings & Language',
    'topbar.panel': 'AI Panel',
    'topbar.panel.title': 'Toggle contextual panel',

    // Unified Right-Side 4-Tab Contextual Panel
    'panel.ariaLabel': 'Contextual collaboration panel',
    'panel.tabs.ariaLabel': 'Panel tabs',
    'panel.tab.assistant': 'AI Assistant',
    'panel.tab.versions': 'Versions',
    'panel.tab.skills': 'Skills',
    'panel.tab.cursors': 'Live Cursors',

    // Tab 1: AI Assistant
    'assistant.title': 'AI Assistant',
    'assistant.ready': 'Ready',
    'assistant.focus': 'Focused on: {doc}',
    'assistant.configModel': 'Model Setup',
    'assistant.configModel.title': 'Configure AI model endpoint',
    'assistant.clear.title': 'Start new chat',
    'assistant.pendingTitle': 'Pending Your Approval',
    'assistant.allow': 'Allow',
    'assistant.reject': 'Reject',
    'assistant.welcomeTitle': '{product} · AI Assistant',
    'assistant.welcomeSub': 'Focused on this document. Ask in plain language to analyze, edit, or audit—every action supports replay and version history.',
    'assistant.inputPlaceholder': 'Tell me what you want to do, e.g. summarize or edit…',
    'assistant.send.title': 'Send (Enter)',
    'assistant.hint': 'Press Enter to send · Every AI task records replay & creates a version layer',

    // Tab 2: Version Graph / LayerFS
    'versions.title': 'Version Layers',
    'versions.sub': 'LayerFS delta graph · Fork, replay, or restore any node',
    'versions.branchLabel': 'Track',
    'versions.branchTitle': 'Switch version track',
    'versions.mainBadge': 'Main',
    'versions.newBranch': '+ Fork',
    'versions.newBranch.title': 'Fork a new track from current head',
    'versions.saveBase': 'Save Base Layer',
    'versions.diff': 'Compare Selected',
    'versions.diff.title': 'Select two layers to compare diff',
    'versions.empty': 'No version layers yet. Every edit or base snapshot creates a LayerFS node here.',
    'versions.baseLayer': 'Base Layer',
    'versions.deltaLayer': 'Delta +{depth}',
    'versions.checkTitle': 'Select two layers to compare',
    'versions.replayTitle': 'Replay layer changes',
    'versions.forkTitle': 'Fork new track from this layer',
    'versions.restoreTitle': 'Restore to this layer',
    'versions.justNow': 'Just now',
    'versions.minsAgo': '{n}m ago',
    'versions.initLayer': 'Initial base layer',
    'versions.manualLayer': 'Manual checkpoint layer',

    // Tab 3: Agent Skills
    'skills.title': 'Agent Skills',
    'skills.sub': 'Progressive SKILL.md workflows and references',
    'skills.filterCurrent': 'Current App',
    'skills.filterAll': 'All',
    'skills.importToggle': 'Import',
    'skills.importNamePlaceholder': 'Skill id, e.g. my-sop',
    'skills.importContentPlaceholder': 'Paste SKILL.md content with YAML frontmatter…',
    'skills.importSubmit': 'Save Skill',
    'skills.empty': 'No matching skills found',
    'skills.enabled': 'Enabled',
    'skills.disabled': 'Disabled',
    'skills.sourceBuiltin': 'Built-in',
    'skills.sourceWorkspace': 'Workspace',
    'skills.sourceExternal': 'External',
    'skills.rounds': 'Max rounds {count}',
    'skills.useInChat': 'Use in Chat',
    'skills.previewTitle': 'Skill Preview',
    'skills.previewPlaceholder': 'Select any skill to preview its SKILL.md instructions.',

    // Tab 4: Live Cursors / Multi-Cursor Presence
    'cursors.title': 'Live Cursors',
    'cursors.sub': 'Concurrent agent selections & follow mode',
    'cursors.hide': 'Hide Overlay',
    'cursors.show': 'Show Overlay',
    'cursors.demo': 'Multi-Cursor Demo',
    'cursors.clear': 'Clear All',
    'cursors.empty': 'No active cursors yet. External MCP agents and AI tasks appear here in real time.',
    'cursors.follow': 'Follow',
    'cursors.following': 'Following',
    'cursors.phase.reading': 'Reading',
    'cursors.phase.staging': 'Staging',
    'cursors.phase.executing': 'Writing',
    'cursors.phase.error': 'Alert',

    // Bottom Floating Replay Capsule
    'replay.ariaLabel': 'AI motion replay controls',
    'replay.defaultTitle': 'AI Motion Replay',
    'replay.play': 'Play',
    'replay.pause': 'Pause',
    'replay.prev': 'Previous step',
    'replay.next': 'Next step',
    'replay.speedTitle': 'Cycle playback speed',
    'replay.scrubberLabel': 'Replay timeline',
    'replay.collapse': 'Collapse',
    'replay.expand': 'Expand replay',
    'replay.dismiss': 'Dismiss replay bar',
    'replay.stepFallback': 'Running step',
    'replay.empty': 'No replay steps available',
    'replay.done': 'Replay complete',

    // Settings Modal
    'settings.title': 'Settings',
    'settings.sub': 'Switch interface language or configure any OpenAI-compatible model endpoint',
    'settings.modelSection': 'AI Model Endpoint',
    'settings.preset.ollama': 'Ollama Local',
    'settings.preset.deepseek': 'DeepSeek',
    'settings.preset.openai': 'OpenAI',
    'settings.preset.siliconflow': 'SiliconFlow',
    'settings.baseUrl': 'Base URL',
    'settings.baseUrl.ph': 'e.g. http://localhost:11434/v1 or https://api.openai.com/v1',
    'settings.apiKey': 'API Key (optional for local Ollama)',
    'settings.model': 'Model Name',
    'settings.model.ph': 'e.g. qwen2.5:14b / deepseek-chat / gpt-4o',
    'settings.localNote': 'Saved locally in your browser only',
    'settings.save': 'Save Settings'
  }
};

const localeListeners = new Set();

function normalizeLocale(raw) {
  const s = String(raw || '').trim().toLowerCase();
  if (s === 'en' || s === 'en-us') return 'en-US';
  if (s === 'zh' || s === 'zh-cn') return 'zh-CN';
  return null;
}

function detectInitialLocale() {
  try {
    if (typeof window !== 'undefined' && window.location) {
      const params = new URLSearchParams(window.location.search);
      const fromQuery = normalizeLocale(params.get('lang'));
      if (fromQuery) return fromQuery;
    }
    if (typeof localStorage !== 'undefined') {
      const saved = normalizeLocale(localStorage.getItem(STORAGE_KEY));
      if (saved) return saved;
    }
  } catch {
    // Ignore storage/location access errors in restricted contexts.
  }
  return 'zh-CN';
}

let currentLocale = detectInitialLocale();
if (typeof document !== 'undefined' && document.documentElement) {
  document.documentElement.lang = currentLocale;
}

export function getSupportedLocales() {
  return [...SUPPORTED];
}

export function getMessages(locale = currentLocale) {
  const normalized = normalizeLocale(locale) || 'zh-CN';
  return { ...(MESSAGES[normalized] || MESSAGES['zh-CN']) };
}

export function registerMessages(locale, entries) {
  const normalized = normalizeLocale(locale);
  if (!normalized || !entries || typeof entries !== 'object') return;
  Object.assign(MESSAGES[normalized], entries);
}

export function getLocale() {
  return currentLocale;
}

export function setLocale(nextLocale) {
  const normalized = normalizeLocale(nextLocale) || 'zh-CN';
  if (normalized === currentLocale) return currentLocale;
  currentLocale = normalized;

  if (typeof document !== 'undefined' && document.documentElement) {
    document.documentElement.lang = currentLocale;
  }
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(STORAGE_KEY, currentLocale);
    }
  } catch {
    // Ignore storage errors.
  }

  if (typeof document !== 'undefined') {
    applyI18nToDom(document);
  }

  for (const listener of [...localeListeners]) {
    try {
      listener(currentLocale);
    } catch {
      // Isolate listener errors.
    }
  }

  if (typeof window !== 'undefined' && typeof CustomEvent === 'function') {
    window.dispatchEvent(new CustomEvent('oas:locale-change', { detail: { locale: currentLocale } }));
  }

  return currentLocale;
}

export function toggleLocale() {
  return setLocale(currentLocale === 'zh-CN' ? 'en-US' : 'zh-CN');
}

export function onLocaleChange(listener) {
  if (typeof listener !== 'function') return () => {};
  localeListeners.add(listener);
  return () => {
    localeListeners.delete(listener);
  };
}

export function t(key, params = null) {
  const dict = MESSAGES[currentLocale] || MESSAGES['zh-CN'];
  let template = dict[key] ?? MESSAGES['zh-CN'][key] ?? key;
  if (params && typeof params === 'object') {
    for (const [k, v] of Object.entries(params)) {
      template = template.replaceAll(`{${k}}`, String(v ?? ''));
    }
  }
  return template;
}

export function applyI18nToDom(root = typeof document !== 'undefined' ? document : null) {
  if (!root || typeof root.querySelectorAll !== 'function') return;

  root.querySelectorAll('[data-i18n]').forEach((el) => {
    const key = el.getAttribute('data-i18n');
    if (key) el.textContent = t(key);
  });
  root.querySelectorAll('[data-i18n-title]').forEach((el) => {
    const key = el.getAttribute('data-i18n-title');
    if (key) el.setAttribute('title', t(key));
  });
  root.querySelectorAll('[data-i18n-placeholder]').forEach((el) => {
    const key = el.getAttribute('data-i18n-placeholder');
    if (key) el.setAttribute('placeholder', t(key));
  });
  root.querySelectorAll('[data-i18n-aria]').forEach((el) => {
    const key = el.getAttribute('data-i18n-aria');
    if (key) el.setAttribute('aria-label', t(key));
  });
}
