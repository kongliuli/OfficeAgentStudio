// src/Studio.Web.Core/core/i18n.js
// Unified Bilingual i18n Module (zh-CN / en-US) with live pub-sub & product message registration

const STORAGE_KEY = 'oas.locale.v1';
export const SUPPORTED_LOCALES = ['zh-CN', 'en-US'];

const MESSAGES = {
  'zh-CN': {
    // Common & Site
    'site.title': '智办工作台 · Office Agent Studio',
    'site.title.product': '{productName} · 智办工作台',
    'lang.toggle': 'EN',
    'lang.toggle.title': '切换为 English',
    'common.close': '关闭',
    'common.cancel': '取消',
    'common.save': '保存',
    'common.restore': '恢复',
    'common.items': '{count} 项',
    'common.confirm': '确认',

    // Product Metadata (used by independent product hosts or defaults)
    'product.excel.name': '智办表格',
    'product.excel.defaultDoc': '销售数据示例.xlsx',
    'product.excel.export': '导出表格',
    'product.excel.prompt1': '帮我总结当前表格的核心数据并找出最高增长项',
    'product.excel.prompt2': '在表尾自动增加一行「合计」并用公式求和',
    'product.excel.prompt3': '检查表格里有没有公式错误或异常数值',

    'product.word.name': '智办文档',
    'product.word.defaultDoc': 'Q4 业务报告.docx',
    'product.word.export': '导出文档',
    'product.word.prompt1': '帮我梳理这份文档的核心要点并给出润色建议',
    'product.word.prompt2': '用修订模式把文中略显口语的表述改得更正式',
    'product.word.prompt3': '对关键结论段添加一条审阅批注',

    'product.pdf.name': '智办 PDF',
    'product.pdf.defaultDoc': '财务披露文档.pdf',
    'product.pdf.export': '导出 PDF',
    'product.pdf.prompt1': '帮我提炼这份 PDF 的目录结构与核心关键信息',
    'product.pdf.prompt2': '找出文档里的关键数字与风险提示并高亮标出',
    'product.pdf.prompt3': '总结第 1 页的主要内容',

    'product.ppt.name': '智办演示',
    'product.ppt.defaultDoc': 'Q4 经营汇报.pptx',
    'product.ppt.export': '导出演示',
    'product.ppt.prompt1': '检查整套幻灯片有没有文字溢出或排版重叠',
    'product.ppt.prompt2': '为当前页生成一段简洁自然的演讲备注',
    'product.ppt.prompt3': '总结这份演示文稿的核心结构并给出优化建议',

    // 48px Minimal Topbar
    'topbar.doc.title': '切换当前文档',
    'topbar.sync.title': '实时同步状态',
    'topbar.sync.connecting': '连接中',
    'topbar.sync.online': '已同步',
    'topbar.sync.reconnecting': '重连中',
    'topbar.sync.offline': '离线演示',
    'topbar.import': '导入',
    'topbar.import.title': '导入本地文件',
    'topbar.export': '导出',
    'topbar.export.title': '导出当前文件',
    'topbar.replay': '重播',
    'topbar.replay.title': '重播 AI 操作动画过程',
    'topbar.settings.title': 'AI 模型设置',
    'topbar.panelToggle': '侧栏',
    'topbar.panelToggle.title': '展开或收起右侧上下文面板',
    'topbar.readonly': '只读保护',

    // Unified Right Docked 4-Tab Panel
    'panel.ariaLabel': '上下文辅助面板',
    'panel.tab.assistant': 'AI 助手',
    'panel.tab.versions': '版本线',
    'panel.tab.skills': '技能',
    'panel.tab.cursors': '动态光标',
    'panel.tab.review': '审阅',
    'panel.tab.audit': '版式体检',

    // Import Loading & Drag-Drop
    'import.title': '正在高速导入文件…',
    'import.done.title': '导入完成',
    'import.stage.prepare': '准备传输',
    'import.stage.upload': '1/3 正在上传文件…',
    'import.stage.saving': '2/3 上传完毕，正在落盘…',
    'import.stage.render': '2/3 正在解析版式与渲染画面…',
    'import.stage.done': '3/3 导入完成（耗时 {sec}s）',
    'import.toast.done': '✓ 已导入 {name}（{sec}s）',
    'import.toast.badType': '当前应用仅支持导入 {accept} 文件',
    'import.toast.failed': '导入文件失败',
    'import.err.network': '网络传输中断，请重试',
    'import.err.abort': '已取消导入',
    'drop.title': '松开鼠标即可导入文件',
    'drop.sub': '支持导入 {accept} 文件',

    // Bottom Floating Replay Capsule & Pointer
    'replay.ariaLabel': 'AI 操作回放控制条',
    'replay.defaultTitle': '正在重播 AI 操作过程…',
    'replay.prev': '上一步',
    'replay.next': '下一步',
    'replay.pause': '暂停',
    'replay.resume': '继续',
    'replay.stop': '结束',
    'replay.scrubLabel': '回放进度',
    'replay.pointerDefault': 'AI 正在操作',
    'replay.stepLabel': '{title} · 第 {step}/{total} 步：{label}',
    'replay.stepFallback': '执行步骤',
    'replay.done': '重播完成',
    'replay.demoBtn': '▶ 预览 AI 操作动画与重播',
    'replay.demoTitle': '{product} 操作回放演示',
    'replay.sessionBtn': '▶ 重播这 {count} 步操作',
    'replay.sessionTitle': '重播本次 AI 操作',
    'replay.commitTitle': '重播版本层：{title}',
    'replay.demo.step1': '扫描文档核心结构与目标区域',
    'replay.demo.step2': '核对关键指标与上下文依赖',
    'replay.demo.step3': '执行结构化更新并高亮变更',
    'replay.demo.step4': '自动保存 LayerFS 新版本层',

    // Tab 1: AI Assistant
    'chat.title': 'AI 办公助手',
    'chat.ready': '准备就绪',
    'chat.focus': '当前专注：{doc}',
    'chat.configModel': '配置模型',
    'chat.configModel.title': '点击配置模型接口',
    'chat.clear.title': '开启新对话',
    'chat.pendingTitle': '待您确认的操作',
    'chat.welcomeTitle': '{product} · AI 办公助手',
    'chat.welcomeSub': '专注当前文档，所有 AI 操作自动录制动画并生成可回溯的 LayerFS 版本层。',
    'chat.inputPlaceholder': '输入指令，或键入 / 调用技能…',
    'chat.send.title': '发送（Enter）',
    'chat.hint': 'Enter 发送 · Shift+Enter 换行 · 输入 / 触发技能补全',
    'chat.thinking': '正在理解需求并操作当前文档…',
    'chat.executingApproved': '正在按您的确认执行操作…',
    'chat.cancelled': '已取消该操作，文档内容保持不变。',
    'chat.needConfirm': '需要您的确认',
    'chat.needConfirmCount': '需要您的确认（{count}）',
    'chat.allow': '允许执行',
    'chat.stepDone': '已完成操作',
    'chat.stepRunning': '执行中…',
    'chat.streamingThinking': '正在实时思考与调度工具…',
    'chat.quickSkillsTitle': '快捷技能',
    'chat.noModelHint': '请先点击「配置模型」填写接口地址与模型名称（本地 Ollama 可留空 Key）。',
    'chat.requestFailed': '请求模型失败，请检查模型设置。',
    'chat.networkError': '连接助手服务失败：{message}',
    'chat.completed': '已完成。',
    'chat.approvalApprovedNote': '用户在工作台允许',
    'chat.approvalRejectedNote': '用户在工作台取消',

    // Tab 2: LayerFS Version Graph
    'history.title': '分层版本线',
    'history.sub': 'LayerFS 增量叠层 · 分叉、对比、重播与恢复',
    'history.branchLabel': '轨道',
    'history.branchTitle': '切换版本轨道',
    'history.mainBranch': '主轨道 (main)',
    'history.mainBadge': '主方案',
    'history.newBranch': '+ 分叉',
    'history.newBranch.title': '从当前最新层分叉新轨道',
    'history.saveBase': '保存基础层',
    'history.diff': '对比选中层',
    'history.diff.title': '勾选两个层后对比差异',
    'history.empty': '暂无版本层记录。每次编辑或保存基础层后，这里将展示分层版本拓扑图。',
    'history.baseLayer': '基础层',
    'history.deltaLayer': '叠加层 +{depth}',
    'history.checkTitle': '勾选两层对比差异',
    'history.replayTitle': '重播此层变更动画',
    'history.forkTitle': '从此层分叉新方案',
    'history.restoreTitle': '恢复到此层',
    'history.justNow': '刚刚',
    'history.minsAgo': '{n} 分钟前',
    'history.initLayer': '初始基础层',
    'history.manualLayer': '手动保存版本层',
    'history.importDoc': '导入文档：{name}',
    'history.confirmRestore': '确定将当前文档恢复到「{title}」（{time}）吗？',
    'history.promptFork': '从该层分叉新轨道，请输入方案名称（例如 option-b）：',
    'history.promptNewBranch': '请输入新轨道名称（例如 option-b）：',
    'history.promptCheckpoint': '为当前基础层写一句简短总结：',
    'history.defaultCheckpoint': '保存当前版本',
    'history.forkFailed': '创建分叉轨道失败',
    'history.diffTitle': '层间差异（共 {count} 处）',
    'history.diffEmpty': '这两个版本层之间没有内容差异。',
    'history.diffAdd': '新增',
    'history.diffRemove': '删除',
    'history.diffReplace': '修改',
    'history.diffCell': '单元格 {a1}（{prop}）',
    'history.diffPropFormula': '公式',
    'history.diffPropValue': '数值',
    'history.diffPropCell': '单元格',
    'history.diffSlide': '第 {index} 页幻灯片',
    'history.diffParagraph': '文档第 {index} 段',
    'history.diffHighlight': 'PDF 批注 #{index}',
    'history.diffGeneric': '内容变更',
    'history.autoSavedHint': '当前文档的每次修改已自动生成版本层。',

    // Tab 3: Agent Skills Library (13+ SKILL.md workflows)
    'skills.title': 'Agent 技能库',
    'skills.subtitle': '按需加载 SKILL.md 工作流与参考资料',
    'skills.refresh': '刷新',
    'skills.importToggle': '导入技能',
    'skills.importNamePlaceholder': '技能标识，如 my-report-sop',
    'skills.importFileBtn': '选择 .md',
    'skills.importContentPlaceholder': '粘贴包含 YAML Frontmatter 的 SKILL.md 内容…',
    'skills.importSubmit': '保存到工作区',
    'skills.importSuccess': '已导入技能：{name}',
    'skills.importError': '导入失败：{error}',
    'skills.importValidation': '请填写技能名称与内容',
    'skills.filterAll': '全部',
    'skills.filterCurrent': '当前应用',
    'skills.empty': '暂无匹配技能',
    'skills.enabled': '已启用',
    'skills.disabled': '已禁用',
    'skills.sourceBuiltin': '内置',
    'skills.sourceWorkspace': '工作区',
    'skills.sourceExternal': '外部',
    'skills.rounds': '轮次上限',
    'skills.refs': '参考文档',
    'skills.previewPlaceholder': '点击上方技能卡片查看 SKILL.md 正文与参考资料。',
    'skills.truncated': '内容超过 64 KB 已截断显示。',
    'skills.loadError': '读取技能失败：{error}',
    'skills.toggleError': '切换状态失败：{error}',
    'skills.useInChat': '插入对话',
    'skills.backToMain': 'SKILL.md',
    'skills.slashEmpty': '无匹配技能',
    'skills.newSkill': '+ 新建',
    'skills.editSkill': '编辑',
    'skills.deleteSkill': '删除',
    'skills.confirmDelete': '确定删除本地技能「{name}」吗？',
    'skills.deleteSuccess': '已删除本地技能：{name}',
    'skills.deleteError': '删除失败：{error}',
    'skills.editorCreateTitle': '新建本地技能',
    'skills.editorEditTitle': '编辑本地技能：{name}',
    'skills.fieldName': '技能标识 (slug)',
    'skills.fieldNamePh': '仅限字母、数字、-、_，如 weekly-summary',
    'skills.fieldDesc': '技能描述',
    'skills.fieldDescPh': '简要说明该技能适用的办公场景与目标',
    'skills.fieldApps': '适用应用',
    'skills.fieldMaxRounds': '最大轮次 (1–20)',
    'skills.fieldTriggers': '触发关键词（逗号分隔）',
    'skills.fieldTriggersPh': '如：周报, 汇总, 总结',
    'skills.fieldTools': '推荐工具（逗号分隔）',
    'skills.fieldToolsPh': '如：excel_read_range, word_format_blocks',
    'skills.fieldBody': '技能指令正文 (Markdown)',
    'skills.fieldBodyPh': '输入分步工作流指令、输出规范与注意事项…',
    'skills.saveSuccess': '已保存技能：{name}',
    'skills.saveError': '保存失败：{error}',
    'skills.saveValidation': '请填写合法的技能标识与指令正文',
    'skills.readonlyHint': '内置/外部技能为只读，仅可切换启用、快捷触发与 MCP 暴露状态',
    'skills.quickTrigger': '快捷触发',
    'skills.quickTriggerOn': '已绑定快捷触发',
    'skills.quickTriggerOff': '未绑定快捷触发',
    'skills.quickRun': '触发',
    'skills.mcpExpose': 'MCP 暴露',
    'skills.mcpExposed': 'MCP 已暴露',
    'skills.mcpHidden': 'MCP 已隐藏',
    'skills.configError': '更新技能状态失败：{error}',
    'skills.editableBadge': '可编辑',
    'skills.readonlyBadge': '只读',

    // Tab 4: Live Multi-Cursors Presence
    'cursors.panelTitle': '实时多光标',
    'cursors.panelSub': '并发 Agent 选区高亮与跟随模式',
    'cursors.hide': '隐藏叠加',
    'cursors.show': '显示叠加',
    'cursors.demo': '多光标演示',
    'cursors.clear': '清除全部',
    'cursors.empty': '当前暂无活跃光标。外部 MCP Agent 操作文档时将在此实时呈现，或点击「多光标演示」体验并发协作。',
    'cursors.follow': '跟随',
    'cursors.following': '跟随中',
    'cursors.phase.reading': '读取',
    'cursors.phase.staging': '规划',
    'cursors.phase.executing': '写入',
    'cursors.phase.error': '告警',
    'cursors.otherSheet': '跨表',
    'cursors.demo.analyst': '数据分析师',
    'cursors.demo.modeler': '建模助手',
    'cursors.demo.auditor': '审阅审计员',
    'cursors.demo.step1a': '扫描核心区域 A1:D3',
    'cursors.demo.step1b': '规划汇总行 A4:C4',
    'cursors.demo.step1c': '核验关联依赖 D2:D3',
    'cursors.demo.step2a': '对比趋势变化',
    'cursors.demo.step2b': '写入结构化更新',
    'cursors.demo.step2c': '审计通过 · 无异常',

    // Shared AI Model Settings Modal
    'settings.title': 'AI 模型设置',
    'settings.sub': '支持本地 Ollama / LM Studio 或任意兼容 OpenAI 接口的云端模型',
    'settings.preset.ollama': 'Ollama 本地',
    'settings.preset.deepseek': 'DeepSeek',
    'settings.preset.openai': 'OpenAI',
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
    'settings.diagTitle': '模型诊断状态',
    'settings.diagLoading': '正在检测服务端模型状态…',
    'settings.diagReady': '已就绪',
    'settings.diagDegraded': '降级模式',
    'settings.diagUnconfigured': '未配置',
    'settings.diagOffline': '诊断接口暂不可用',
    'settings.diagChatLabel': '对话模型',
    'settings.diagVisionLabel': '视觉模型',
    'settings.probeBtn': '测试连通性',
    'settings.probing': '正在探测连通性…',
    'handoff.exportBtn': '协作导出',
    'handoff.exportTitle': '导出标准跨产品 Handoff JSON 供其他应用导入',
    'handoff.exportSuccess': '✓ 已导出标准协作 JSON（{file}）',
    'handoff.exportFailed': '导出协作 JSON 失败：{error}',
    'handoff.importBtn': '导入协作 JSON',
    'handoff.importTitle': '导入来自其他产品的标准 Handoff JSON',
    'handoff.importSuccess': '✓ 已导入来自 {source} 的结构化内容',
    'handoff.importFailed': '导入协作 JSON 失败：{error}'
  },

  'en-US': {
    // Common & Site
    'site.title': 'Office Agent Studio',
    'site.title.product': '{productName} · Office Agent Studio',
    'lang.toggle': '中文',
    'lang.toggle.title': 'Switch to 简体中文',
    'common.close': 'Close',
    'common.cancel': 'Cancel',
    'common.save': 'Save',
    'common.restore': 'Restore',
    'common.items': '{count} items',
    'common.confirm': 'Confirm',

    // Product Metadata
    'product.excel.name': 'ExcelAgent',
    'product.excel.defaultDoc': 'Sales_Sample.xlsx',
    'product.excel.export': 'Export Sheet',
    'product.excel.prompt1': 'Summarize the key metrics and identify the top growth driver',
    'product.excel.prompt2': 'Add a Total row at the bottom with SUM formulas',
    'product.excel.prompt3': 'Check this workbook for formula errors or anomalies',

    'product.word.name': 'WordAgent',
    'product.word.defaultDoc': 'Q4_Business_Report.docx',
    'product.word.export': 'Export Doc',
    'product.word.prompt1': 'Summarize the key points and suggest polishing edits',
    'product.word.prompt2': 'Refine casual phrasing into formal business tone with Track Changes',
    'product.word.prompt3': 'Add a review comment on the executive summary paragraph',

    'product.pdf.name': 'PdfAgent',
    'product.pdf.defaultDoc': 'Financial_Filing.pdf',
    'product.pdf.export': 'Export PDF',
    'product.pdf.prompt1': 'Extract the outline and key takeaways from this PDF',
    'product.pdf.prompt2': 'Find key figures and risk factors and highlight them',
    'product.pdf.prompt3': 'Summarize the main points on page 1',

    'product.ppt.name': 'PptAgent',
    'product.ppt.defaultDoc': 'Q4_Executive_Deck.pptx',
    'product.ppt.export': 'Export Deck',
    'product.ppt.prompt1': 'Audit the entire deck for text overflow or overlapping shapes',
    'product.ppt.prompt2': 'Generate concise, natural speaker notes for the current slide',
    'product.ppt.prompt3': 'Summarize the deck structure and suggest improvements',

    // 48px Minimal Topbar
    'topbar.doc.title': 'Switch active document',
    'topbar.sync.title': 'Live sync status',
    'topbar.sync.connecting': 'Connecting',
    'topbar.sync.online': 'Synced',
    'topbar.sync.reconnecting': 'Reconnecting',
    'topbar.sync.offline': 'Offline Demo',
    'topbar.import': 'Import',
    'topbar.import.title': 'Import local file',
    'topbar.export': 'Export',
    'topbar.export.title': 'Export current document',
    'topbar.replay': 'Replay',
    'topbar.replay.title': 'Replay AI action animation',
    'topbar.settings.title': 'AI Model Settings',
    'topbar.panelToggle': 'Panel',
    'topbar.panelToggle.title': 'Toggle right contextual panel',
    'topbar.readonly': 'Read-only',

    // Unified Right Docked 4-Tab Panel
    'panel.ariaLabel': 'Contextual side panel',
    'panel.tab.assistant': 'AI Assistant',
    'panel.tab.versions': 'Versions',
    'panel.tab.skills': 'Skills',
    'panel.tab.cursors': 'Cursors',
    'panel.tab.review': 'Review',
    'panel.tab.audit': 'Audit',

    // Import Loading & Drag-Drop
    'import.title': 'Importing file…',
    'import.done.title': 'Import Complete',
    'import.stage.prepare': 'Preparing transfer',
    'import.stage.upload': '1/3 Uploading file…',
    'import.stage.saving': '2/3 Uploaded, saving to workspace…',
    'import.stage.render': '2/3 Parsing layout and rendering…',
    'import.stage.done': '3/3 Done ({sec}s)',
    'import.toast.done': '✓ Imported {name} ({sec}s)',
    'import.toast.badType': 'This app only supports {accept} files',
    'import.toast.failed': 'Failed to import file',
    'import.err.network': 'Upload interrupted, please retry',
    'import.err.abort': 'Import cancelled',
    'drop.title': 'Drop file to import',
    'drop.sub': 'Supports {accept} files',

    // Bottom Floating Replay Capsule & Pointer
    'replay.ariaLabel': 'AI motion replay controls',
    'replay.defaultTitle': 'Replaying AI actions…',
    'replay.prev': 'Prev',
    'replay.next': 'Next',
    'replay.pause': 'Pause',
    'replay.resume': 'Resume',
    'replay.stop': 'Stop',
    'replay.scrubLabel': 'Replay timeline',
    'replay.pointerDefault': 'AI is working',
    'replay.stepLabel': '{title} · Step {step}/{total}: {label}',
    'replay.stepFallback': 'Running step',
    'replay.done': 'Replay complete',
    'replay.demoBtn': '▶ Preview AI Motion & Replay',
    'replay.demoTitle': '{product} Motion Demo',
    'replay.sessionBtn': '▶ Replay {count} steps',
    'replay.sessionTitle': 'Replay AI session',
    'replay.commitTitle': 'Replay layer: {title}',
    'replay.demo.step1': 'Scan document structure and target region',
    'replay.demo.step2': 'Verify key metrics and contextual dependencies',
    'replay.demo.step3': 'Apply structured update with live highlight',
    'replay.demo.step4': 'Save new LayerFS version automatically',

    // Tab 1: AI Assistant
    'chat.title': 'AI Assistant',
    'chat.ready': 'Ready',
    'chat.focus': 'Focused on: {doc}',
    'chat.configModel': 'Model Setup',
    'chat.configModel.title': 'Configure AI model endpoint',
    'chat.clear.title': 'Start new chat',
    'chat.pendingTitle': 'Pending Your Approval',
    'chat.welcomeTitle': '{product} · AI Assistant',
    'chat.welcomeSub': 'Focused on this document. Every AI action animates live and creates a restorable LayerFS version.',
    'chat.inputPlaceholder': 'Describe a task, or type / to invoke a skill…',
    'chat.send.title': 'Send (Enter)',
    'chat.hint': 'Enter to send · Shift+Enter newline · Type / for skill autocomplete',
    'chat.thinking': 'Understanding your request and working on the document…',
    'chat.executingApproved': 'Executing approved action…',
    'chat.cancelled': 'Action cancelled. Document remains unchanged.',
    'chat.needConfirm': 'Confirmation Required',
    'chat.needConfirmCount': 'Confirmation Required ({count})',
    'chat.allow': 'Allow',
    'chat.stepDone': 'Completed',
    'chat.stepRunning': 'Running…',
    'chat.streamingThinking': 'Thinking and coordinating tools in real time…',
    'chat.quickSkillsTitle': 'Quick Skills',
    'chat.noModelHint': 'Please click "Model Setup" to enter your Base URL and Model (API Key is optional for local Ollama).',
    'chat.requestFailed': 'Model request failed. Please verify your model settings.',
    'chat.networkError': 'Failed to reach assistant service: {message}',
    'chat.completed': 'Completed.',
    'chat.approvalApprovedNote': 'Approved in studio workspace',
    'chat.approvalRejectedNote': 'Cancelled in studio workspace',

    // Tab 2: LayerFS Version Graph
    'history.title': 'Version Layers',
    'history.sub': 'LayerFS delta graph · Fork, diff, replay, or restore',
    'history.branchLabel': 'Track',
    'history.branchTitle': 'Switch version track',
    'history.mainBranch': 'Main (main)',
    'history.mainBadge': 'Main',
    'history.newBranch': '+ Fork',
    'history.newBranch.title': 'Fork a new track from current head',
    'history.saveBase': 'Save Base',
    'history.diff': 'Compare',
    'history.diff.title': 'Select two layers to compare diff',
    'history.empty': 'No version layers yet. Every edit or checkpoint creates a visual LayerFS node here.',
    'history.baseLayer': 'Base Layer',
    'history.deltaLayer': 'Delta +{depth}',
    'history.checkTitle': 'Select two layers to compare',
    'history.replayTitle': 'Replay layer changes',
    'history.forkTitle': 'Fork new track from this layer',
    'history.restoreTitle': 'Restore to this layer',
    'history.justNow': 'Just now',
    'history.minsAgo': '{n}m ago',
    'history.initLayer': 'Initial base layer',
    'history.manualLayer': 'Manual checkpoint layer',
    'history.importDoc': 'Imported document: {name}',
    'history.confirmRestore': 'Restore document to "{title}" ({time})?',
    'history.promptFork': 'Fork a new track from this layer. Enter track name (e.g. option-b):',
    'history.promptNewBranch': 'Enter new track name (e.g. option-b):',
    'history.promptCheckpoint': 'Write a short summary for this base layer:',
    'history.defaultCheckpoint': 'Save current version',
    'history.forkFailed': 'Failed to create fork track',
    'history.diffTitle': 'Layer Diff ({count} changes)',
    'history.diffEmpty': 'No content differences between the selected layers.',
    'history.diffAdd': 'Add',
    'history.diffRemove': 'Remove',
    'history.diffReplace': 'Edit',
    'history.diffCell': 'Cell {a1} ({prop})',
    'history.diffPropFormula': 'formula',
    'history.diffPropValue': 'value',
    'history.diffPropCell': 'cell',
    'history.diffSlide': 'Slide {index}',
    'history.diffParagraph': 'Paragraph {index}',
    'history.diffHighlight': 'PDF Annotation #{index}',
    'history.diffGeneric': 'Content update',
    'history.autoSavedHint': 'Every change to this document is automatically saved as a version layer.',

    // Tab 3: Agent Skills Library
    'skills.title': 'Agent Skills',
    'skills.subtitle': 'Progressive SKILL.md workflows and references',
    'skills.refresh': 'Refresh',
    'skills.importToggle': 'Import',
    'skills.importNamePlaceholder': 'Skill id, e.g. my-report-sop',
    'skills.importFileBtn': 'Choose .md',
    'skills.importContentPlaceholder': 'Paste SKILL.md content with YAML frontmatter…',
    'skills.importSubmit': 'Save to Workspace',
    'skills.importSuccess': 'Imported skill: {name}',
    'skills.importError': 'Import failed: {error}',
    'skills.importValidation': 'Name and content are required',
    'skills.filterAll': 'All',
    'skills.filterCurrent': 'Current App',
    'skills.empty': 'No matching skills found',
    'skills.enabled': 'Enabled',
    'skills.disabled': 'Disabled',
    'skills.sourceBuiltin': 'Built-in',
    'skills.sourceWorkspace': 'Workspace',
    'skills.sourceExternal': 'External',
    'skills.rounds': 'Max rounds',
    'skills.refs': 'References',
    'skills.previewPlaceholder': 'Select a skill card above to inspect its SKILL.md instructions and references.',
    'skills.truncated': 'Content exceeded 64 KB and was truncated.',
    'skills.loadError': 'Failed to load skill: {error}',
    'skills.toggleError': 'Failed to toggle skill: {error}',
    'skills.useInChat': 'Use in Chat',
    'skills.backToMain': 'SKILL.md',
    'skills.slashEmpty': 'No matching skills',
    'skills.newSkill': '+ New',
    'skills.editSkill': 'Edit',
    'skills.deleteSkill': 'Delete',
    'skills.confirmDelete': 'Delete local skill "{name}"?',
    'skills.deleteSuccess': 'Deleted local skill: {name}',
    'skills.deleteError': 'Delete failed: {error}',
    'skills.editorCreateTitle': 'Create Local Skill',
    'skills.editorEditTitle': 'Edit Local Skill: {name}',
    'skills.fieldName': 'Skill Slug',
    'skills.fieldNamePh': 'ASCII letters, digits, - or _, e.g. weekly-summary',
    'skills.fieldDesc': 'Description',
    'skills.fieldDescPh': 'Briefly describe what this workflow automates',
    'skills.fieldApps': 'Applicable Apps',
    'skills.fieldMaxRounds': 'Max Rounds (1–20)',
    'skills.fieldTriggers': 'Triggers (comma-separated)',
    'skills.fieldTriggersPh': 'e.g. weekly report, summary',
    'skills.fieldTools': 'Recommended Tools (comma-separated)',
    'skills.fieldToolsPh': 'e.g. excel_read_range, word_format_blocks',
    'skills.fieldBody': 'Instructions Body (Markdown)',
    'skills.fieldBodyPh': 'Enter step-by-step workflow instructions and constraints…',
    'skills.saveSuccess': 'Saved skill: {name}',
    'skills.saveError': 'Save failed: {error}',
    'skills.saveValidation': 'Valid skill slug and instructions body are required',
    'skills.readonlyHint': 'Built-in and external skills are read-only; you can still toggle Enabled, Quick Trigger, and MCP Exposure',
    'skills.quickTrigger': 'Quick Trigger',
    'skills.quickTriggerOn': 'Quick Trigger bound',
    'skills.quickTriggerOff': 'Quick Trigger off',
    'skills.quickRun': 'Run',
    'skills.mcpExpose': 'MCP Exposure',
    'skills.mcpExposed': 'MCP Exposed',
    'skills.mcpHidden': 'MCP Hidden',
    'skills.configError': 'Failed to update skill config: {error}',
    'skills.editableBadge': 'Editable',
    'skills.readonlyBadge': 'Read-only',

    // Tab 4: Live Multi-Cursors Presence
    'cursors.panelTitle': 'Live Multi-Cursors',
    'cursors.panelSub': 'Concurrent agent selections & follow mode',
    'cursors.hide': 'Hide Overlay',
    'cursors.show': 'Show Overlay',
    'cursors.demo': 'Run Demo',
    'cursors.clear': 'Clear All',
    'cursors.empty': 'No active cursors yet. External MCP agents appear here in real time, or click "Run Demo" to preview concurrent collaboration.',
    'cursors.follow': 'Follow',
    'cursors.following': 'Following',
    'cursors.phase.reading': 'Reading',
    'cursors.phase.staging': 'Staging',
    'cursors.phase.executing': 'Writing',
    'cursors.phase.error': 'Alert',
    'cursors.otherSheet': 'Other sheet',
    'cursors.demo.analyst': 'Data Analyst',
    'cursors.demo.modeler': 'Modeler',
    'cursors.demo.auditor': 'Review Auditor',
    'cursors.demo.step1a': 'Scanning core range A1:D3',
    'cursors.demo.step1b': 'Staging summary row A4:C4',
    'cursors.demo.step1c': 'Checking dependencies D2:D3',
    'cursors.demo.step2a': 'Comparing trend delta',
    'cursors.demo.step2b': 'Writing structured update',
    'cursors.demo.step2c': 'Audit clean · No issues',

    // Shared AI Model Settings Modal
    'settings.title': 'AI Model Settings',
    'settings.sub': 'Works with local Ollama / LM Studio or any OpenAI-compatible cloud API',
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
    'settings.presetFilled': 'Loaded "{name}" preset',
    'settings.save': 'Save Settings',
    'settings.devSummary': 'Advanced: System Activity Log (Troubleshooting)',
    'settings.diagTitle': 'Model Diagnostics',
    'settings.diagLoading': 'Checking server LLM status…',
    'settings.diagReady': 'Ready',
    'settings.diagDegraded': 'Degraded',
    'settings.diagUnconfigured': 'Unconfigured',
    'settings.diagOffline': 'Diagnostics unavailable',
    'settings.diagChatLabel': 'Chat',
    'settings.diagVisionLabel': 'Vision',
    'settings.probeBtn': 'Test Connection',
    'settings.probing': 'Probing endpoint…',
    'handoff.exportBtn': 'Export Handoff',
    'handoff.exportTitle': 'Export standard cross-product Handoff JSON for other apps',
    'handoff.exportSuccess': '✓ Exported Handoff JSON ({file})',
    'handoff.exportFailed': 'Failed to export Handoff JSON: {error}',
    'handoff.importBtn': 'Import Handoff',
    'handoff.importTitle': 'Import standard Handoff JSON from another product',
    'handoff.importSuccess': '✓ Imported structured content from {source}',
    'handoff.importFailed': 'Failed to import Handoff JSON: {error}'
  }
};

/** @type {Set<(locale: string) => void>} */
const localeListeners = new Set();

function detectInitialLocale() {
  try {
    if (typeof window !== 'undefined' && window.location) {
      const params = new URLSearchParams(window.location.search);
      const q = (params.get('lang') || '').toLowerCase();
      if (q === 'en' || q === 'en-us') return 'en-US';
      if (q === 'zh' || q === 'zh-cn') return 'zh-CN';
    }
    if (typeof localStorage !== 'undefined') {
      const saved = localStorage.getItem(STORAGE_KEY);
      if (saved && SUPPORTED_LOCALES.includes(saved)) return saved;
    }
  } catch { /* ignore in restricted environments */ }
  return 'zh-CN';
}

let currentLocale = detectInitialLocale();
if (typeof document !== 'undefined' && document.documentElement) {
  document.documentElement.lang = currentLocale;
}

/**
 * Returns the active locale ('zh-CN' or 'en-US').
 * @returns {string}
 */
export function getLocale() {
  return currentLocale;
}

/**
 * Returns a shallow copy of the built-in message dictionaries (primarily for testing/inspection).
 * @returns {{ 'zh-CN': Record<string, string>, 'en-US': Record<string, string> }}
 */
export function getMessageCatalog() {
  return {
    'zh-CN': { ...MESSAGES['zh-CN'] },
    'en-US': { ...MESSAGES['en-US'] }
  };
}

/**
 * Registers product-specific or modality-specific translations for a locale.
 * Supports either `registerMessages('zh-CN', { ... })` or `registerMessages({ 'zh-CN': { ... }, 'en-US': { ... } })`.
 *
 * @param {string | Record<string, Record<string, string>>} localeOrMap
 * @param {Record<string, string>} [entries]
 */
export function registerMessages(localeOrMap, entries) {
  if (typeof localeOrMap === 'string') {
    if (!MESSAGES[localeOrMap]) {
      MESSAGES[localeOrMap] = {};
    }
    if (entries && typeof entries === 'object') {
      Object.assign(MESSAGES[localeOrMap], entries);
    }
    return;
  }
  if (localeOrMap && typeof localeOrMap === 'object') {
    for (const [loc, dict] of Object.entries(localeOrMap)) {
      if (!MESSAGES[loc]) MESSAGES[loc] = {};
      if (dict && typeof dict === 'object') {
        Object.assign(MESSAGES[loc], dict);
      }
    }
  }
}

/**
 * Subscribes to live locale changes. Returns an unsubscribe function.
 * @param {(locale: string) => void} listener
 * @returns {() => void}
 */
export function onLocaleChange(listener) {
  if (typeof listener !== 'function') return () => {};
  localeListeners.add(listener);
  return () => {
    localeListeners.delete(listener);
  };
}

/**
 * Switches locale without page reload, updates DOM `[data-i18n*]` bindings, and notifies subscribers.
 * @param {string} nextLocale
 * @returns {string}
 */
export function setLocale(nextLocale) {
  const normalized = SUPPORTED_LOCALES.includes(nextLocale) ? nextLocale : 'zh-CN';
  if (normalized === currentLocale) return currentLocale;
  currentLocale = normalized;

  if (typeof document !== 'undefined' && document.documentElement) {
    document.documentElement.lang = currentLocale;
  }
  try {
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(STORAGE_KEY, currentLocale);
    }
  } catch { /* ignore */ }

  if (typeof document !== 'undefined') {
    applyI18nToDom(document);
  }

  for (const listener of [...localeListeners]) {
    try {
      listener(currentLocale);
    } catch (err) {
      console.error('[Studio.Web.Core] onLocaleChange listener error:', err);
    }
  }

  if (typeof window !== 'undefined' && typeof CustomEvent === 'function') {
    window.dispatchEvent(new CustomEvent('oas:locale-change', { detail: { locale: currentLocale } }));
  }

  return currentLocale;
}

/**
 * Toggles between 'zh-CN' and 'en-US'.
 * @returns {string}
 */
export function toggleLocale() {
  return setLocale(currentLocale === 'zh-CN' ? 'en-US' : 'zh-CN');
}

/**
 * Translates a key in the active locale with `{param}` interpolation.
 * @param {string} key
 * @param {Record<string, unknown> | null} [params]
 * @returns {string}
 */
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

/**
 * Applies translations to all `[data-i18n*]` elements within a root node.
 * @param {ParentNode} [root]
 */
export function applyI18nToDom(root = typeof document !== 'undefined' ? document : null) {
  if (!root || typeof root.querySelectorAll !== 'function') return;
  root.querySelectorAll('[data-i18n]').forEach((node) => {
    const key = node.getAttribute('data-i18n');
    if (key) node.textContent = t(key);
  });
  root.querySelectorAll('[data-i18n-title]').forEach((node) => {
    const key = node.getAttribute('data-i18n-title');
    if (key) node.setAttribute('title', t(key));
  });
  root.querySelectorAll('[data-i18n-placeholder]').forEach((node) => {
    const key = node.getAttribute('data-i18n-placeholder');
    if (key) node.setAttribute('placeholder', t(key));
  });
  root.querySelectorAll('[data-i18n-aria]').forEach((node) => {
    const key = node.getAttribute('data-i18n-aria');
    if (key) node.setAttribute('aria-label', t(key));
  });
}
