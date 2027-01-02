---
name: ppt-outline-to-deck
description: 将长文档、会议纪要或 Markdown 大纲一键拆解并生成整套多版式 PPT 演示文稿（含封面、目录、指标卡片/双栏对比/数据表格/要点页、总结页、母版换肤与演讲者备注）。
apps: [ppt]
triggers: ["长文档转PPT", "大纲生成PPT", "一键生成PPT", "outline to deck", "document to slides", "生成整套演示文稿"]
max_rounds: 16
recommended_tools: [ppt_generate_deck_from_outline, ppt_manage_theme, ppt_edit_slide_content, ppt_audit_layout]
---

# 长文档 / 大纲一键生成整套演示文稿 SOP

帮助用户将长篇报告、产品 PRD、会议纪要或 Markdown 大纲快速转化为结构清晰、视觉统一、自带演讲者备注的专业演示文稿。

## 执行步骤

1. **提炼结构化大纲**
   - 若用户输入为纯文本长文档，先提炼核心主标题（`# 标题`）、副标题及 3–8 个逻辑章节（`## 章节标题`）。
   - 将关键量化数据整理为 `指标名: 数值 (说明)` 格式（自动触发指标卡片版式），将对比项整理为 `### 左栏` / `### 右栏`（自动触发双栏对比版式），将多维明细整理为 Markdown 表格（自动生成原生 OpenXML 表格）。
   - 为每页精简正文，控制在 3–5 个要点，避免信息过载。

2. **选择母版主题与一键成稿**
   - 根据汇报场景选择最匹配的内置主题预设：`executive-blue`（商务蓝）、`tech-cyber`（科技极光）、`emerald-finance`（金融翠绿）、`academic-serif`（学术典雅）、`warm-amber`（暖阳琥珀）、`midnight-dark`（深邃暗夜）。
   - 调用 `ppt_generate_deck_from_outline` 一次性生成封面页、目录页、多版式内容页、总结页及完整演讲者备注，并自动写入 `.pptx` `ThemePart` 与 LayerFS 版本历史。

3. **母版换肤与内容微调**
   - 若用户需要更换配色或字体方案，调用 `ppt_manage_theme`（`apply_preset` 或 `set_custom`）实时切换母版 `ColorScheme` / `FontScheme`。
   - 如有特定页面文案或备注需要精细润色，调用 `ppt_edit_slide_content` 定点更新。

4. **版式体检闭环**
   - 生成完成后调用 `ppt_audit_layout` 复核溢出、重叠与边界留白，确保整套演示文稿可直接进入演讲者模式汇报。

5. **汇报成果**
   - 列出生成的总页数、各页版式分布（封面/目录/指标卡/双栏/表格/总结）、应用的主题方案及审计结果，提示用户可点击右上角「演示预览」进入演讲者模式查看提词备注与计时器。
