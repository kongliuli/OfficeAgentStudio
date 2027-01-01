// src/Studio.Host/wwwroot/i18n.js
// 零依赖轻量级中英双语国际化模块（zh-CN / en-US）

const STORAGE_KEY = 'oas.locale.v1';
const SUPPORTED = ['zh-CN', 'en-US'];

const MESSAGES = {
  'zh-CN': {
    // 通用 & 站点
    'site.title': '智办套件 · Office Agent Studio',
    'site.title.app': '{appName} · 智办 AI 办公套件',
    'lang.toggle': 'EN',
    'lang.toggle.title': '切换为 English',
    'common.close': '关闭',
    'common.cancel': '取消',
    'common.save': '保存',
    'common.restore': '恢复',
    'common.items': '{count} 项',

    // 启动台
    'launcher.title': '智办 AI 办公套件',
    'launcher.sub': '四款独立轻量办公应用，各自专注单一文档，支持实时 AI 动画演示、过程重播与分层版本线。',
    'launcher.open': '独立打开',
    'launcher.note': '每个应用拥有独立的文档列表、独立 AI 对话上下文与独立分层历史版本线，互不干扰。',

    // 四款独立应用
    'app.excel.name': '智办表格',
    'app.excel.desc': '智能分析数据趋势、自动核对与修复公式、可视化的单元格律动写入与回放。',
    'app.excel.defaultDoc': '销售数据示例.xlsx',
    'app.excel.export': '导出表格',
    'app.excel.prompt1': '帮我总结当前表格的核心数据并找出最高增长项',
    'app.excel.prompt2': '在表尾自动增加一行「合计」并用公式求和',
    'app.excel.prompt3': '检查表格里有没有公式错误或异常数值',

    'app.word.name': '智办文档',
    'app.word.desc': '原生修订留痕、合同审阅批注、最终态与修订态一键切换，每步皆可追溯恢复。',
    'app.word.defaultDoc': 'Q4 业务报告.docx',
    'app.word.export': '导出文档',
    'app.word.prompt1': '帮我梳理这份文档的核心要点并给出润色建议',
    'app.word.prompt2': '用修订模式把文中略显口语的表述改得更正式',
    'app.word.prompt3': '对关键结论段添加一条审阅批注',

    'app.pdf.name': '智办 PDF',
    'app.pdf.desc': '离线高清阅读、智能提炼重点、自由框选与 AI 高亮批注，内置隐藏文本安全防护。',
    'app.pdf.defaultDoc': '财务披露文档.pdf',
    'app.pdf.export': '导出 PDF',
    'app.pdf.prompt1': '帮我提炼这份 PDF 的目录结构与核心关键信息',
    'app.pdf.prompt2': '找出文档里的关键数字与风险提示并高亮标出',
    'app.pdf.prompt3': '总结第 1 页的主要内容',

    'app.ppt.name': '智办演示',
    'app.ppt.desc': '高清宽屏演示舞台、自动检查文字溢出与排版重叠、一键生成演讲备注与克隆模板页。',
    'app.ppt.defaultDoc': 'Q4 经营汇报.pptx',
    'app.ppt.export': '导出演示',
    'app.ppt.prompt1': '检查整套幻灯片有没有文字溢出或排版重叠',
    'app.ppt.prompt2': '为当前页生成一段简洁自然的演讲备注',
    'app.ppt.prompt3': '总结这份演示文稿的核心结构并给出优化建议',

    // 顶栏
    'topbar.back': '← 套件',
    'topbar.back.title': '返回独立应用启动台',
    'topbar.doc.title': '切换当前应用的文档',
    'topbar.sync.title': '实时同步状态',
    'topbar.sync.connecting': '连接中',
    'topbar.sync.online': '已同步',
    'topbar.sync.reconnecting': '重连中',
    'topbar.replay': '重播过程',
    'topbar.replay.title': '重播 AI 操作动画过程',
    'topbar.history': '版本线',
    'topbar.history.title': '打开分层历史版本线（LayerFS）',
    'topbar.skills': '技能',
    'topbar.skills.title': '打开 Agent 技能库（SKILL.md）',
    'topbar.import': '导入',
    'topbar.import.title': '导入本地文件',
    'topbar.export': '导出',
    'topbar.export.title': '导出当前文件',
    'topbar.settings.title': 'AI 模型设置',
    'topbar.assistant': 'AI 助手',
    'topbar.assistant.title': '展开或收起 AI 助手',
    'topbar.readonly': '只读保护',

    // 导入加载动画 & 拖拽
    'import.title': '正在高速导入文件…',
    'import.done.title': '导入完成',
    'import.stage.prepare': '准备传输',
    'import.stage.upload': '1/3 正在高速上传文件…',
    'import.stage.saving': '2/3 上传完毕，正在极速落盘…',
    'import.stage.render': '2/3 正在解析版式与渲染画面…',
    'import.stage.done': '3/3 导入完成（耗时 {sec}s）',
    'import.toast.done': '✓ 已导入 {name}（{sec}s）',
    'import.toast.badType': '当前为「{app}」，仅支持导入 {accept} 文件',
    'import.toast.failed': '导入文件失败',
    'import.err.network': '网络传输中断，请重试',
    'import.err.abort': '已取消导入',
    'drop.title': '松开鼠标即可导入文件',
    'drop.sub': '仅导入与当前应用匹配的文件格式',
    'drop.sub.app': '仅支持导入 {accept} 文件（{app}独立空间）',

    // 重播与指针
    'replay.defaultTitle': '正在重播 AI 操作过程…',
    'replay.pause': '⏸ 暂停',
    'replay.resume': '▶ 继续',
    'replay.stop': '✕ 结束',
    'replay.pointerDefault': 'AI 正在操作',
    'replay.stepLabel': '{title} · 第 {step}/{total} 步：{label}',
    'replay.stepFallback': '执行步骤',
    'replay.done': '重播完成',
    'replay.demoBtn': '▶ 预览 AI 操作动画与重播',
    'replay.demoTitle': '{app} 操作回放演示',
    'replay.sessionBtn': '▶ 重播这 {count} 步操作',
    'replay.sessionTitle': '重播本次 AI 操作',
    'replay.commitTitle': '重播层变更：{title}',
    'replay.demo.word1': '定位文档标题与首段',
    'replay.demo.word2': '审阅核心增长数据段落',
    'replay.demo.word3': '以修订模式优化条款措辞',
    'replay.demo.word4': '自动保存新版本层',
    'replay.demo.pdf1': '扫描第 1 页财务指标',
    'replay.demo.pdf2': '定位风险提示段落',
    'replay.demo.pdf3': '添加黄色高亮批注',
    'replay.demo.ppt1': '检查第 1 页主标题排版',
    'replay.demo.ppt2': '优化核心指标卡片文案',
    'replay.demo.ppt3': '补充演讲者备注并存档',
    'replay.demo.excel1': '读取销售数据区域 A1:D3',
    'replay.demo.excel2': '核对华北区增长公式 D2',
    'replay.demo.excel3': '定位汇总行 A4 准备写入',
    'replay.demo.excel4': '写入 Q3/Q4 合计公式并保存版本层',

    // LayerFS 版本线抽屉
    'history.title': '分层版本线',
    'history.sub': '类 LayerFS 增量叠层 · 任意节点可分叉、重播与恢复',
    'history.branchLabel': '当前轨道',
    'history.branchTitle': '切换版本轨道',
    'history.mainBranch': '主轨道 (main)',
    'history.mainBadge': '主方案',
    'history.newBranch': '+ 新分叉',
    'history.newBranch.title': '从当前最新层分叉新轨道',
    'history.saveBase': '保存基础层',
    'history.diff': '对比选中层',
    'history.diff.title': '勾选两个层后对比差异',
    'history.empty': '暂无版本层记录。每次编辑或点击「保存基础层」后，这里会生成可视化的分层 Git 线。',
    'history.baseLayer': '基础层',
    'history.deltaLayer': '叠加层 +{depth}',
    'history.checkTitle': '勾选两层对比差异',
    'history.replayTitle': '重播此层变更动画',
    'history.forkTitle': '从此层分叉新方案',
    'history.restoreTitle': '恢复到此层',
    'history.justNow': '刚刚',
    'history.minsAgo': '{n} 分钟前',
    'history.initLayer': '初始基础层 · 创建示例数据',
    'history.manualLayer': '手动保存版本层',
    'history.importExcel': '导入表格：{name}',
    'history.importWord': '导入文档：{name}',
    'history.importPpt': '导入演示：{name}',
    'history.confirmRestore': '确定将当前文档恢复到「{title}」（{time}）吗？',
    'history.promptFork': '从该层分叉新轨道，请输入方案名称（例如 方案-B）：',
    'history.promptNewBranch': '请输入新轨道名称（例如 方案-B）：',
    'history.promptCheckpoint': '为当前基础层写一句小总结：',
    'history.defaultCheckpoint': '保存当前版本',
    'history.diffTitle': '层间差异（共 {count} 处）',
    'history.diffAdd': '新增',
    'history.diffRemove': '删除',
    'history.diffReplace': '修改',
    'history.autoSavedHint': '当前文档的每次修改已自动生成版本层。',

    // AI 助手侧栏
    'chat.title': 'AI 办公助手',
    'chat.ready': '准备就绪',
    'chat.focus': '当前专注：{doc}',
    'chat.configModel': '配置模型',
    'chat.configModel.title': '点击配置模型接口',
    'chat.clear.title': '开启新对话',
    'chat.pendingTitle': '待您确认的操作',
    'chat.welcomeTitle': '{app} · AI 办公助手',
    'chat.welcomeSub': '仅专注当前文档，互不干扰。你可以用自然语言吩咐我操作，所有过程都会带有可视化动画并支持随时重播。',
    'chat.inputPlaceholder': '直接告诉我你想做什么，例如：帮我分析数据或修改内容…',
    'chat.send.title': '发送（Enter）',
    'chat.hint': '按 Enter 发送 · 每次 AI 操作自动录制动画并生成新版本层',
    'chat.thinking': '正在理解需求并操作当前文档…',
    'chat.executingApproved': '正在按您的确认执行操作…',
    'chat.cancelled': '已取消该操作，文档内容保持不变。',
    'chat.needConfirm': '需要您的确认',
    'chat.needConfirmCount': '需要您的确认（{count}）',
    'chat.allow': '允许执行',
    'chat.stepDone': '已完成操作',
    'chat.noModelHint': '请先点击右上角「配置模型」填写您的模型接口地址与 API Key（本地 Ollama 可留空 Key）。',

    // 模型设置弹窗
    'settings.title': 'AI 模型设置',
    'settings.sub': '支持本地 Ollama / LM Studio 或任意兼容 OpenAI 接口的云端模型',
    'settings.preset.ollama': 'Ollama 本地',
    'settings.preset.siliconflow': '硅基流动',
    'settings.baseUrl': '接口地址（Base URL）',
    'settings.baseUrl.ph': '例如 http://localhost:11434/v1 或 https://api.deepseek.com/v1',
    'settings.apiKey': 'API Key（本地 Ollama 可留空）',
    'settings.model': '模型名称（Model）',
    'settings.model.ph': '例如 qwen2.5:14b / deepseek-chat / gpt-4o',
    'settings.localNote': '配置仅保存在当前浏览器本地',
    'settings.presetFilled': '已填充「{name}」默认配置',
    'settings.save': '保存设置',
    'settings.devSummary': '高级：系统活动记录（仅排查问题时使用）',

    // PPT Viewer
    'ppt.loadFailed': '加载 PPT 失败（HTTP {status}）',
    'ppt.empty': '空白演示文稿',
    'ppt.pageCounter': '第 {cur} / {total} 页',
    'ppt.aspectRatio': ' · 比例 {ratio}',
    'ppt.cloneSlide': '克隆本页',
    'ppt.audit': '排版检查',
    'ppt.auditClean': '当前页排版正常，无文字溢出或重叠',
    'ppt.auditWarn': '⚠ 排版提醒',
    'ppt.auditBarTitle': '本页排版检查（{count} 处提醒）',
    'ppt.editTextTitle': '编辑选中文本',
    'ppt.saveChanges': '保存修改',
    'ppt.notesTitle': '演讲者备注',
    'ppt.notesEmpty': '暂无演讲者备注',

    // Word Viewer
    'word.loadFailed': '加载文档失败（HTTP {status}）',
    'word.empty': '空白文档',
    'word.modeMarkup': '显示修订',
    'word.modeFinal': '最终态预览',
    'word.acceptAll': '全部接受',
    'word.rejectAll': '全部拒绝',
    'word.reviewTitle': '修订与批注',
    'word.noRevisions': '当前文档暂无待处理修订',
    'word.commentsTitle': '批注列表',
    'word.noComments': '暂无批注',
    'word.addComment': '添加批注',

    // PDF Viewer
    'pdf.loadFailed': '加载 PDF 失败（HTTP {status}）',
    'pdf.loading': '正在渲染 PDF 页面…',
    'pdf.pageCounter': '第 {cur} / {total} 页',
    'pdf.annotations': '高亮与批注',
    'pdf.noAnnotations': '暂无高亮批注，可在左侧框选或让 AI 标出重点',

    // 多光标 Presence 面板
    'cursors.toggleLabel': '光标',
    'cursors.toggleTitle': '查看与跟随实时多光标',
    'cursors.panelTitle': '实时多光标',
    'cursors.panelSub': '并发 Agent 选区高亮与跟随',
    'cursors.hide': '隐藏',
    'cursors.show': '显示',
    'cursors.demo': '多光标演示',
    'cursors.clear': '清除全部',
    'cursors.empty': '当前暂无活跃光标。外部 MCP Agent 操作表格时将在此实时呈现，或点击上方「多光标演示」体验并发协作。',
    'cursors.follow': '跟随',
    'cursors.following': '跟随中',
    'cursors.phase.reading': '读取',
    'cursors.phase.staging': '规划',
    'cursors.phase.executing': '写入',
    'cursors.phase.error': '告警',
    'cursors.otherSheet': '跨表',
    'cursors.demo.analyst': '数据分析师',
    'cursors.demo.modeler': '建模助手',
    'cursors.demo.auditor': '公式审计员',
    'cursors.demo.step1a': '扫描销售趋势 A1:D3',
    'cursors.demo.step1b': '准备合计行 A4:C4',
    'cursors.demo.step1c': '核验增长公式 D2:D3',
    'cursors.demo.step2a': '对比华北/华南均值',
    'cursors.demo.step2b': '写入 SUM 求和公式',
    'cursors.demo.step2c': '追踪依赖关系与异常',
    'cursors.demo.step3a': '汇总核心指标报告',
    'cursors.demo.step3b': '校验 D4 汇总结果',
    'cursors.demo.step3c': '审计通过 · 无循环引用',

    // 独立工作台（ExcelAgent & WordAgent）
    'workbench.tab.ai': 'AI',
    'workbench.tab.review': '批注',
    'workbench.tab.versions': '版本线',
    'workbench.tab.cursors': '多光标',
    'workbench.tab.skills': '技能',
    'workbench.rail.toggle': '工作台',
    'workbench.rail.toggleTitle': '展开或收起右侧上下文栏',
    'workbench.replay.last': '重播上次',
    'workbench.replay.demo': '动画演示',
    'workbench.replay.barLabel': '动作重播',
    'workbench.skills.openDrawer': '管理与导入技能',
    'workbench.skills.emptyApp': '当前应用暂无专属技能，可点击上方「管理与导入技能」浏览全部或导入自定义 SKILL.md。',
    'workbench.skills.use': '使用',
    'workbench.skills.preview': '预览',
    'workbench.skills.activeHint': '已加载技能 /{name}',
    'workbench.diff.none': '这两个版本层之间没有内容差异。',
    'workbench.diff.cell': '单元格 {a1}（{prop}）',
    'workbench.diff.propFormula': '公式',
    'workbench.diff.propValue': '数值',
    'workbench.diff.propCell': '单元格',
    'workbench.diff.wordBlock': '文档第 {n} 段',
    'workbench.diff.generic': '内容变更',
    'workbench.export.failed': '导出文件失败',
    'workbench.export.started': '已开始导出 {name}',
    'workbench.branch.failed': '创建分叉轨道失败',
    'workbench.chat.failed': '请求模型失败，请检查模型设置。',
    'workbench.chat.netErr': '连接助手服务失败：{err}',
    'workbench.chat.done': '已完成。',
    'workbench.chat.replayPrefix': '重播：{text}',
    'workbench.chat.approvalDoneReplay': '刚刚完成的操作回放',
    'workbench.chat.execErr': '执行时网络异常：{err}',

    // 智办表格专属
    'excel.workspaceTitle': '智办表格 · ExcelAgent',
    'excel.docSubtitle': '全宽表格画布 · 智能公式与版本线',
    'excel.sampleWorkbook': 'Q4 财务销售汇总',
    'excel.sampleSheet': '销售统计',

    // 智办文档专属三栏工作台
    'word.workspaceTitle': '智办文档 · WordAgent',
    'word.outline.title': '文档大纲',
    'word.outline.toggleTitle': '展开或收起左侧文档大纲',
    'word.outline.empty': '当前文档暂无标题层级，可在右侧让 AI 生成结构化章节。',
    'word.outline.stats': '{blocks} 段 · {tables} 表',
    'word.mode.revisions': '修订态',
    'word.mode.final': '最终态',
    'word.mode.original': '原始态',
    'word.paper.empty': '空白文档',
    'word.paper.selectedBlock': '当前选中段落：{blockId}',
    'word.paper.noBlockSelected': '点击正文任意段落可添加批注或发起修订',
    'word.rev.ins': '新增',
    'word.rev.del': '删除',
    'word.rev.accept': '✓ 接受',
    'word.rev.reject': '✕ 拒绝',
    'word.rev.pendingCount': '待审批修订（{count}）',
    'word.rev.resolvedToast': '已处理 {count} 处修订',
    'word.rev.resolveFailed': '处理修订失败',
    'word.comment.badge': '批注 #{id}',
    'word.comment.count': '审阅批注（{count}）',
    'word.comment.placeholder': '输入针对选中段落的审阅批注…',
    'word.comment.submit': '发送批注',
    'word.comment.added': '已添加批注到 {blockId}',
    'word.comment.failed': '添加批注失败',
    'word.propose.title': '发起修订（留痕）',
    'word.propose.findPh': '查找原文片段…',
    'word.propose.replacePh': '替换为新文本…',
    'word.propose.submit': '生成修订',
    'word.propose.added': '已在 {blockId} 生成修订记录',
    'word.propose.failed': '生成修订失败，请确认原文片段匹配当前段落',
    'word.ws.updated': '已同步最新文档修订'
  },

  'en-US': {
    // Common & Site
    'site.title': 'Office Agent Studio',
    'site.title.app': '{appName} · Office Agent Studio',
    'lang.toggle': '中文',
    'lang.toggle.title': 'Switch to 简体中文',
    'common.close': 'Close',
    'common.cancel': 'Cancel',
    'common.save': 'Save',
    'common.restore': 'Restore',
    'common.items': '{count} items',

    // Launcher
    'launcher.title': 'Office Agent Studio',
    'launcher.sub': 'Four standalone lightweight Office apps—each focused on a single document with live AI motion, step replay, and LayerFS version history.',
    'launcher.open': 'Open App',
    'launcher.note': 'Each app maintains its own document list, independent AI conversation context, and isolated LayerFS version timeline.',

    // Four standalone apps
    'app.excel.name': 'Sheets Studio',
    'app.excel.desc': 'Analyze trends, audit and repair formulas, and watch live cell animations with full step-by-step replay.',
    'app.excel.defaultDoc': 'Sales_Sample.xlsx',
    'app.excel.export': 'Export Sheet',
    'app.excel.prompt1': 'Summarize the key metrics and identify the top growth driver',
    'app.excel.prompt2': 'Add a Total row at the bottom with SUM formulas',
    'app.excel.prompt3': 'Check this workbook for formula errors or anomalies',

    'app.word.name': 'Docs Studio',
    'app.word.desc': 'Native tracked changes, contract review comments, one-click markup/final toggle, and instant layer restore.',
    'app.word.defaultDoc': 'Q4_Business_Report.docx',
    'app.word.export': 'Export Doc',
    'app.word.prompt1': 'Summarize the key points and suggest polishing edits',
    'app.word.prompt2': 'Refine casual phrasing into formal business tone with Track Changes',
    'app.word.prompt3': 'Add a review comment on the executive summary paragraph',

    'app.pdf.name': 'PDF Studio',
    'app.pdf.desc': 'Offline crisp rendering, AI insight extraction, visual highlights & annotations, and hidden-text injection defense.',
    'app.pdf.defaultDoc': 'Financial_Filing.pdf',
    'app.pdf.export': 'Export PDF',
    'app.pdf.prompt1': 'Extract the outline and key takeaways from this PDF',
    'app.pdf.prompt2': 'Find key figures and risk factors and highlight them',
    'app.pdf.prompt3': 'Summarize the main points on page 1',

    'app.ppt.name': 'Slides Studio',
    'app.ppt.desc': 'High-fidelity slide stage, layout overflow & overlap audit, one-click speaker notes, and slide cloning.',
    'app.ppt.defaultDoc': 'Q4_Executive_Deck.pptx',
    'app.ppt.export': 'Export Deck',
    'app.ppt.prompt1': 'Audit the entire deck for text overflow or overlapping shapes',
    'app.ppt.prompt2': 'Generate concise, natural speaker notes for the current slide',
    'app.ppt.prompt3': 'Summarize the deck structure and suggest improvements',

    // Topbar
    'topbar.back': '← Suite',
    'topbar.back.title': 'Back to App Launcher',
    'topbar.doc.title': 'Switch document in this app',
    'topbar.sync.title': 'Live sync status',
    'topbar.sync.connecting': 'Connecting',
    'topbar.sync.online': 'Synced',
    'topbar.sync.reconnecting': 'Reconnecting',
    'topbar.replay': 'Replay',
    'topbar.replay.title': 'Replay AI action animation',
    'topbar.history': 'Versions',
    'topbar.history.title': 'Open LayerFS version graph',
    'topbar.skills': 'Skills',
    'topbar.skills.title': 'Open Agent Skills library (SKILL.md)',
    'topbar.import': 'Import',
    'topbar.import.title': 'Import local file',
    'topbar.export': 'Export',
    'topbar.export.title': 'Export current document',
    'topbar.settings.title': 'AI Model Settings',
    'topbar.assistant': 'AI Assistant',
    'topbar.assistant.title': 'Toggle AI Assistant pane',
    'topbar.readonly': 'Read-only',

    // Import Loading Animation & Drag-Drop
    'import.title': 'Importing file…',
    'import.done.title': 'Import Complete',
    'import.stage.prepare': 'Preparing transfer',
    'import.stage.upload': '1/3 Uploading file…',
    'import.stage.saving': '2/3 Uploaded, saving to workspace…',
    'import.stage.render': '2/3 Parsing layout and rendering…',
    'import.stage.done': '3/3 Done ({sec}s)',
    'import.toast.done': '✓ Imported {name} ({sec}s)',
    'import.toast.badType': '"{app}" only supports {accept} files',
    'import.toast.failed': 'Failed to import file',
    'import.err.network': 'Upload interrupted, please retry',
    'import.err.abort': 'Import cancelled',
    'drop.title': 'Drop file to import',
    'drop.sub': 'Only file formats supported by this app are accepted',
    'drop.sub.app': 'Supports {accept} files ({app} isolated workspace)',

    // Replay & Ghost Pointer
    'replay.defaultTitle': 'Replaying AI actions…',
    'replay.pause': '⏸ Pause',
    'replay.resume': '▶ Resume',
    'replay.stop': '✕ Stop',
    'replay.pointerDefault': 'AI is working',
    'replay.stepLabel': '{title} · Step {step}/{total}: {label}',
    'replay.stepFallback': 'Running step',
    'replay.done': 'Replay complete',
    'replay.demoBtn': '▶ Preview AI Motion & Replay',
    'replay.demoTitle': '{app} Motion Demo',
    'replay.sessionBtn': '▶ Replay {count} steps',
    'replay.sessionTitle': 'Replay AI session',
    'replay.commitTitle': 'Replay layer: {title}',
    'replay.demo.word1': 'Locate document title and opening paragraph',
    'replay.demo.word2': 'Review core growth metrics section',
    'replay.demo.word3': 'Refine wording using Track Changes',
    'replay.demo.word4': 'Save new version layer automatically',
    'replay.demo.pdf1': 'Scan financial metrics on Page 1',
    'replay.demo.pdf2': 'Locate risk disclosure paragraph',
    'replay.demo.pdf3': 'Add yellow highlight annotation',
    'replay.demo.ppt1': 'Inspect title layout on Slide 1',
    'replay.demo.ppt2': 'Refine key metric card copy',
    'replay.demo.ppt3': 'Add speaker notes and save layer',
    'replay.demo.excel1': 'Read sales data range A1:D3',
    'replay.demo.excel2': 'Verify North region growth formula D2',
    'replay.demo.excel3': 'Target summary row A4 for update',
    'replay.demo.excel4': 'Write Q3/Q4 SUM formulas and save layer',

    // LayerFS History Drawer
    'history.title': 'Version Layers',
    'history.sub': 'LayerFS-style delta graph · Fork, replay, or restore any node',
    'history.branchLabel': 'Track',
    'history.branchTitle': 'Switch version track',
    'history.mainBranch': 'Main (main)',
    'history.mainBadge': 'Main',
    'history.newBranch': '+ Fork',
    'history.newBranch.title': 'Fork a new track from current head',
    'history.saveBase': 'Save Base Layer',
    'history.diff': 'Compare Selected',
    'history.diff.title': 'Select two layers to compare diff',
    'history.empty': 'No version layers yet. Every edit or manual save creates a visual LayerFS node here.',
    'history.baseLayer': 'Base Layer',
    'history.deltaLayer': 'Delta +{depth}',
    'history.checkTitle': 'Select two layers to compare',
    'history.replayTitle': 'Replay layer changes',
    'history.forkTitle': 'Fork new track from this layer',
    'history.restoreTitle': 'Restore to this layer',
    'history.justNow': 'Just now',
    'history.minsAgo': '{n}m ago',
    'history.initLayer': 'Initial base layer · Sample data',
    'history.manualLayer': 'Manual checkpoint layer',
    'history.importExcel': 'Imported sheet: {name}',
    'history.importWord': 'Imported doc: {name}',
    'history.importPpt': 'Imported deck: {name}',
    'history.confirmRestore': 'Restore document to "{title}" ({time})?',
    'history.promptFork': 'Fork a new track from this layer. Enter track name (e.g. option-b):',
    'history.promptNewBranch': 'Enter new track name (e.g. option-b):',
    'history.promptCheckpoint': 'Write a short summary for this base layer:',
    'history.defaultCheckpoint': 'Save current version',
    'history.diffTitle': 'Layer Diff ({count} changes)',
    'history.diffAdd': 'Add',
    'history.diffRemove': 'Remove',
    'history.diffReplace': 'Edit',
    'history.autoSavedHint': 'Every change to this document is automatically saved as a version layer.',

    // AI Assistant Side Pane
    'chat.title': 'AI Assistant',
    'chat.ready': 'Ready',
    'chat.focus': 'Focused on: {doc}',
    'chat.configModel': 'Model Setup',
    'chat.configModel.title': 'Configure AI model endpoint',
    'chat.clear.title': 'Start new chat',
    'chat.pendingTitle': 'Pending Your Approval',
    'chat.welcomeTitle': '{app} · AI Assistant',
    'chat.welcomeSub': 'Focused exclusively on this document. Ask in plain language—every action animates live and can be replayed anytime.',
    'chat.inputPlaceholder': 'Tell me what you want to do, e.g. analyze data or edit content…',
    'chat.send.title': 'Send (Enter)',
    'chat.hint': 'Press Enter to send · Every AI task records animation & saves one version layer',
    'chat.thinking': 'Understanding your request and working on the document…',
    'chat.executingApproved': 'Executing approved action…',
    'chat.cancelled': 'Action cancelled. Document remains unchanged.',
    'chat.needConfirm': 'Confirmation Required',
    'chat.needConfirmCount': 'Confirmation Required ({count})',
    'chat.allow': 'Allow',
    'chat.stepDone': 'Completed',
    'chat.noModelHint': 'Please click "Model Setup" above to enter your Base URL and API Key (Key is optional for local Ollama).',

    // Model Settings Modal
    'settings.title': 'AI Model Settings',
    'settings.sub': 'Works with local Ollama / LM Studio or any OpenAI-compatible cloud API',
    'settings.preset.ollama': 'Ollama Local',
    'settings.preset.siliconflow': 'SiliconFlow',
    'settings.baseUrl': 'Base URL',
    'settings.baseUrl.ph': 'e.g. http://localhost:11434/v1 or https://api.openai.com/v1',
    'settings.apiKey': 'API Key (optional for local Ollama)',
    'settings.model': 'Model Name',
    'settings.model.ph': 'e.g. qwen2.5:14b / deepseek-chat / gpt-4o',
    'settings.localNote': 'Saved locally in your browser only',
    'settings.presetFilled': 'Loaded "{name}" preset',
    'settings.save': 'Save Settings',
    'settings.devSummary': 'Advanced: System Activity Log (Troubleshooting)',

    // PPT Viewer
    'ppt.loadFailed': 'Failed to load presentation (HTTP {status})',
    'ppt.empty': 'Empty Presentation',
    'ppt.pageCounter': 'Slide {cur} / {total}',
    'ppt.aspectRatio': ' · Ratio {ratio}',
    'ppt.cloneSlide': 'Duplicate Slide',
    'ppt.audit': 'Layout Audit',
    'ppt.auditClean': 'Slide layout looks clean—no overflow or overlap detected.',
    'ppt.auditWarn': '⚠ Layout Notice',
    'ppt.auditBarTitle': 'Slide Layout Audit ({count} notices)',
    'ppt.editTextTitle': 'Edit Selected Text',
    'ppt.saveChanges': 'Save Changes',
    'ppt.notesTitle': 'Speaker Notes',
    'ppt.notesEmpty': 'No speaker notes',

    // Word Viewer
    'word.loadFailed': 'Failed to load document (HTTP {status})',
    'word.empty': 'Empty Document',
    'word.modeMarkup': 'Show Markup',
    'word.modeFinal': 'Final Preview',
    'word.acceptAll': 'Accept All',
    'word.rejectAll': 'Reject All',
    'word.reviewTitle': 'Revisions & Comments',
    'word.noRevisions': 'No pending revisions in this document',
    'word.commentsTitle': 'Comments',
    'word.noComments': 'No comments yet',
    'word.addComment': 'Add Comment',

    // PDF Viewer
    'pdf.loadFailed': 'Failed to load PDF (HTTP {status})',
    'pdf.loading': 'Rendering PDF pages…',
    'pdf.pageCounter': 'Page {cur} / {total}',
    'pdf.annotations': 'Highlights & Notes',
    'pdf.noAnnotations': 'No highlights yet. Select a region or ask AI to highlight key passages.',

    // Multi-cursor Presence Panel
    'cursors.toggleLabel': 'Cursors',
    'cursors.toggleTitle': 'Inspect and follow live multi-cursors',
    'cursors.panelTitle': 'Live Multi-Cursors',
    'cursors.panelSub': 'Concurrent agent selections & follow mode',
    'cursors.hide': 'Hide',
    'cursors.show': 'Show',
    'cursors.demo': 'Multi-Cursor Demo',
    'cursors.clear': 'Clear All',
    'cursors.empty': 'No active cursors yet. External MCP agents appear here in real time, or click "Multi-Cursor Demo" to preview concurrent collaboration.',
    'cursors.follow': 'Follow',
    'cursors.following': 'Following',
    'cursors.phase.reading': 'Reading',
    'cursors.phase.staging': 'Staging',
    'cursors.phase.executing': 'Writing',
    'cursors.phase.error': 'Alert',
    'cursors.otherSheet': 'Other sheet',
    'cursors.demo.analyst': 'Data Analyst',
    'cursors.demo.modeler': 'Modeler',
    'cursors.demo.auditor': 'Formula Auditor',
    'cursors.demo.step1a': 'Scanning sales A1:D3',
    'cursors.demo.step1b': 'Staging total row A4:C4',
    'cursors.demo.step1c': 'Checking formulas D2:D3',
    'cursors.demo.step2a': 'Comparing North/South',
    'cursors.demo.step2b': 'Writing SUM formulas',
    'cursors.demo.step2c': 'Tracing dependencies',
    'cursors.demo.step3a': 'Summarizing KPI insights',
    'cursors.demo.step3b': 'Verifying D4 total',
    'cursors.demo.step3c': 'Audit clean · No cycles',

    // Standalone Workbenches (ExcelAgent & WordAgent)
    'workbench.tab.ai': 'AI',
    'workbench.tab.review': 'Review',
    'workbench.tab.versions': 'Versions',
    'workbench.tab.cursors': 'Cursors',
    'workbench.tab.skills': 'Skills',
    'workbench.rail.toggle': 'Workspace',
    'workbench.rail.toggleTitle': 'Toggle right context panel',
    'workbench.replay.last': 'Replay Last',
    'workbench.replay.demo': 'Motion Demo',
    'workbench.replay.barLabel': 'Action Replay',
    'workbench.skills.openDrawer': 'Manage & Import Skills',
    'workbench.skills.emptyApp': 'No app-specific skills yet. Click "Manage & Import Skills" above to browse all or import a custom SKILL.md.',
    'workbench.skills.use': 'Use',
    'workbench.skills.preview': 'Preview',
    'workbench.skills.activeHint': 'Skill /{name} ready',
    'workbench.diff.none': 'No content differences between these two layers.',
    'workbench.diff.cell': 'Cell {a1} ({prop})',
    'workbench.diff.propFormula': 'Formula',
    'workbench.diff.propValue': 'Value',
    'workbench.diff.propCell': 'Cell',
    'workbench.diff.wordBlock': 'Paragraph #{n}',
    'workbench.diff.generic': 'Content change',
    'workbench.export.failed': 'Failed to export file',
    'workbench.export.started': 'Export started: {name}',
    'workbench.branch.failed': 'Failed to create branch',
    'workbench.chat.failed': 'Model request failed. Please check your model settings.',
    'workbench.chat.netErr': 'Failed to reach assistant service: {err}',
    'workbench.chat.done': 'Done.',
    'workbench.chat.replayPrefix': 'Replay: {text}',
    'workbench.chat.approvalDoneReplay': 'Replay approved action',
    'workbench.chat.execErr': 'Network error during execution: {err}',

    // ExcelAgent specific
    'excel.workspaceTitle': 'Sheets Studio · ExcelAgent',
    'excel.docSubtitle': 'Full-width Spreadsheet Canvas · AI Formulas & Layers',
    'excel.sampleWorkbook': 'Q4 Sales Summary',
    'excel.sampleSheet': 'Sales Summary',

    // WordAgent 3-column workbench
    'word.workspaceTitle': 'Docs Studio · WordAgent',
    'word.outline.title': 'Outline',
    'word.outline.toggleTitle': 'Toggle left document outline',
    'word.outline.empty': 'No headings yet. Ask AI on the right to draft structured sections.',
    'word.outline.stats': '{blocks} blocks · {tables} tables',
    'word.mode.revisions': 'Revisions',
    'word.mode.final': 'Final',
    'word.mode.original': 'Original',
    'word.paper.empty': 'Empty document',
    'word.paper.selectedBlock': 'Selected block: {blockId}',
    'word.paper.noBlockSelected': 'Click any paragraph to add a comment or propose a tracked edit',
    'word.rev.ins': 'Insert',
    'word.rev.del': 'Delete',
    'word.rev.accept': '✓ Accept',
    'word.rev.reject': '✕ Reject',
    'word.rev.pendingCount': 'Pending Revisions ({count})',
    'word.rev.resolvedToast': 'Resolved {count} revision(s)',
    'word.rev.resolveFailed': 'Failed to resolve revisions',
    'word.comment.badge': 'Comment #{id}',
    'word.comment.count': 'Comments ({count})',
    'word.comment.placeholder': 'Write a review comment for the selected block…',
    'word.comment.submit': 'Post Comment',
    'word.comment.added': 'Comment added to {blockId}',
    'word.comment.failed': 'Failed to add comment',
    'word.propose.title': 'Propose Tracked Edit',
    'word.propose.findPh': 'Text to find in block…',
    'word.propose.replacePh': 'Replacement text…',
    'word.propose.submit': 'Propose Edit',
    'word.propose.added': 'Tracked edit created on {blockId}',
    'word.propose.failed': 'Failed to propose edit—check that find text matches the block',
    'word.ws.updated': 'Document revisions synced'
  }
};

function detectInitialLocale() {
  try {
    const params = new URLSearchParams(window.location.search);
    const q = (params.get('lang') || '').toLowerCase();
    if (q === 'en' || q === 'en-us') return 'en-US';
    if (q === 'zh' || q === 'zh-cn') return 'zh-CN';

    const saved = localStorage.getItem(STORAGE_KEY);
    if (saved && SUPPORTED.includes(saved)) return saved;
  } catch { /* ignore */ }
  return 'zh-CN';
}

let currentLocale = detectInitialLocale();
document.documentElement.lang = currentLocale;

export function getLocale() {
  return currentLocale;
}

export function setLocale(nextLocale) {
  const normalized = SUPPORTED.includes(nextLocale) ? nextLocale : 'zh-CN';
  if (normalized === currentLocale) return currentLocale;
  currentLocale = normalized;
  document.documentElement.lang = currentLocale;
  try {
    localStorage.setItem(STORAGE_KEY, currentLocale);
  } catch { /* ignore */ }
  applyI18nToDom(document);
  window.dispatchEvent(new CustomEvent('oas:locale-change', { detail: { locale: currentLocale } }));
  return currentLocale;
}

export function toggleLocale() {
  return setLocale(currentLocale === 'zh-CN' ? 'en-US' : 'zh-CN');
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

export function applyI18nToDom(root = document) {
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
