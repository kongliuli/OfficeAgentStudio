---
name: ppt-polish-and-audit
description: 对已有 PPT 进行全稿精修、文案润色、术语统一、排版审计修复与演讲者备注补齐时使用。
apps: [ppt]
triggers: ["润色PPT", "检查排版", "修复重叠", "统一术语", "polish ppt", "audit slides"]
max_rounds: 14
recommended_tools: [ppt_read_slides_batch, ppt_search_and_replace, ppt_audit_layout, ppt_manage_shapes, ppt_edit_slide_content]
---

# PPT 精修与排版审计 SOP

用于在不破坏原模板风格与结构的前提下，批量诊断并修复整稿文案、排版与备注质量问题。

## 执行步骤

1. **批量通读全稿**
   - 调用 `ppt_read_slides_batch` 一次性读取多页（或全部关键页）的标题、正文结构、备注与元素位置，建立全局视角。
   - 避免单页反复试探性读取，节约工具轮次。

2. **全局排版健康扫描**
   - 调用 `ppt_audit_layout` 定位所有重叠、越界、文本框溢出、字体过小或标题层级混乱问题，按严重程度排序。

3. **术语与文案统一**
   - 若发现公司名、产品名、指标口径或错别字跨页不一致，调用 `ppt_search_and_replace` 执行批量替换（先核实范围与影响，写清 `commit_message`）。
   - 优化冗长标题为结论式短标题，保留原有项目符号层级与重点强调。

4. **定点几何与视觉修复**
   - 使用 `ppt_manage_shapes` 修复审计报告中的元素重叠、边界溢出、边距不均与字号失调问题。
   - 若涉及删除多余或冗余形状，注意审批确认提示；不要擅自删除关键数据元素。

5. **补齐演讲者备注（按需）**
   - 当页面过于精炼或用户要求准备讲稿时，调用 `ppt_edit_slide_content` 为每页补充 2–4 句自然的演讲者备注（包含过渡语与核心数据口播）。

6. **二次审计验收**
   - 修改完成后再次调用 `ppt_audit_layout` 验证缺陷已清零或显著下降。
   - 向用户汇总修复前后对照清单（页码、修改项、仍需人工确认的视觉细节）。
