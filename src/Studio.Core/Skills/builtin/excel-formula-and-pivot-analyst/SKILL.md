---
name: excel-formula-and-pivot-analyst
description: 多工作表跨表引用图谱分析、公式错误根因溯源调试与动态透视汇总表（SUMIFS/COUNTIFS/AVERAGEIFS）自动建模流程
apps: [excel]
max_rounds: 16
recommended_tools:
  - excel_inspect_workbook
  - excel_analyze_cross_sheet_refs
  - excel_debug_formula
  - excel_create_pivot_summary
  - excel_audit_formulas
  - excel_apply_edits
  - excel_write_table
  - workspace_focus_viewport
---

# Excel 跨表引用分析、公式调试与动态透视建模（Formula & Pivot Analyst）

面向包含多工作表联动、复杂公式链路、公式错误排查或需要自动生成动态透视汇总表的 Excel 工作簿，按以下标准流程执行：

## 标准步骤

1. **工作簿结构与跨表图谱扫描**：
   - 先调用 `excel_inspect_workbook(detail="skeleton")` 确认所有 Sheet 名称、行列规模与公式分布。
   - 调用 `excel_analyze_cross_sheet_refs` 获取工作表级依赖图谱（`sheet_dependency_graph`）、跨表断链（`broken_references`）与跨表循环引用（`circular_references`）。
   - 如需聚焦关键指标单元格，传入 `sheet_name` 与 `cell_a1` 获取完整前驱/后继跨表链路，并在前端同步触发公式溯源动画。

2. **公式错误根因溯源与修复**：
   - 调用 `excel_debug_formula` 扫描工作簿或指定单元格的 `#REF!`、`#DIV/0!`、`#VALUE!`、`#NAME?`、`#N/A`、`#NUM!` 与循环引用。
   - 优先定位 `is_root_cause: true` 的上游根因单元格，结合 `dependency_chain` 与 `fix_suggestions` 使用 `excel_apply_edits` 定向修复（例如补充分母保护 `IFERROR(...)`、修正缺失工作表引用或断开循环依赖）。
   - 修复后再次调用 `excel_audit_formulas` 验证 **0 错误、0 循环引用**。

3. **动态透视表 / 汇总表自动生成**：
   - 调用 `excel_create_pivot_summary` 指定 `source_sheet_name`、`row_field`、可选 `column_field` 及 `value_fields`（支持 `sum`/`count`/`average`/`min`/`max`）。
   - 默认启用 `use_dynamic_formulas: true`、`include_grand_total_row: true` 与 `include_grand_total_column: true`，生成可动态重算的原生 `SUMIFS`/`COUNTIFS`/`AVERAGEIFS`/`MINIFS`/`MAXIFS` 透视表，并自动应用表头、维度与总计样式。

4. **可视化回放与摘要汇报**：
   - 工具调用会自动高亮源数据区、错误根因单元格与透视汇总表，并将溯源链路接入 Motion Replay 逐帧重播。
   - 完成后输出「跨表依赖图谱摘要 → 错误根因与修复记录 → 动态透视表范围与核心汇总指标」。
