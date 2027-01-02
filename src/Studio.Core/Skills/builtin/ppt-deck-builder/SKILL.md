---
name: ppt-deck-builder
description: 新建、扩写或重构汇报型 PPT 演示文稿时使用，提供母版与主题审视、叙事大纲规划、新建页面/形状/图文图表及排版审计闭环 SOP。
apps: [ppt]
triggers: ["汇报PPT", "制作PPT", "新建幻灯片", "deck", "重构排版", "build presentation"]
max_rounds: 16
recommended_tools: [ppt_inspect_deck, ppt_create_slide, ppt_manage_shapes, ppt_manage_media, ppt_manage_tables_and_charts, ppt_audit_layout]
---

# PPT 汇报稿构建 SOP

帮助用户从零搭建或深度重构结构清晰、视觉统一、无重叠溢出的专业演示文稿。

## 执行步骤

1. **审视母版与现状**
   - 调用 `ppt_inspect_deck` 读取幻灯片尺寸、总页数、现有布局母版（SlideLayout）清单与主题风格。
   - 优先沿用模板已有母版版式与配色，避免硬编码违背模板视觉体系的颜色。

2. **规划叙事大纲**
   - 遵循“结论先行（SCQA / 金字塔结构）”：封面 → 核心结论/目录 → 分论点（每页一个核心观点，结论式标题）→ 数据支撑/对比 → 行动计划与下一步。
   - 控制单页信息密度：正文不超过 3–5 个要点，避免大段文字墙。

3. **逐页搭建内容**
   - 调用 `ppt_create_slide` 基于合适的 `SlideLayout` 新建页面并填充占位符标题与副标题。
   - 使用 `ppt_manage_shapes` 创建信息卡片、圆角强调框、步骤条或调整位置/尺寸/层级，确保同组元素左对齐、等距分布。
   - 需要视觉配图或替换占位图时，调用 `ppt_manage_media` 等比插入/替换图片，避免拉伸变形。
   - 涉及定量对比与指标趋势时，优先调用 `ppt_manage_tables_and_charts` 写入结构化表格或原生柱状/折线/饼图，而不是手工堆叠文本。
   - 每次修改均填写清晰的中文 `commit_message`。

4. **排版审计与自检闭环**
   - 全部页面搭建或重构完成后，必须调用 `ppt_audit_layout` 检查文字溢出、元素重叠、越界及字号异常。
   - 针对审计发现的每一项高/中优先级问题，调用 `ppt_manage_shapes` 或内容编辑工具修正，并再次运行 `ppt_audit_layout` 复核直至通过。

5. **收尾汇报**
   - 概括新增/重构的页码结构、图表/视觉亮点及排版审计结果，提醒用户已自动保存历史版本可随时回滚。
