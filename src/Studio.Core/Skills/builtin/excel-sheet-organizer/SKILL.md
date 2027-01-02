---
name: excel-sheet-organizer
description: 复杂/脏乱多工作表 Excel 工作簿的体检、清洗、标准化重组、跨表公式建模、多光标协同与零错误审计流程
apps: [excel]
max_rounds: 16
recommended_tools:
  - excel_inspect_workbook
  - excel_read_range
  - excel_analyze_cross_sheet_refs
  - excel_debug_formula
  - excel_create_pivot_summary
  - excel_audit_formulas
  - excel_query_and_aggregate
  - excel_modify_structure
  - excel_write_table
  - excel_apply_edits
  - excel_transform_range
  - workspace_focus_viewport
---

# Excel 表格体检与标准化梳理（Sheet Organizer）

面对包含合并大标题、多子表混排、文本数值混杂（如 `"180+"`、`"8→6"`、`"¥259"`）或缺失汇总公式的真实 Excel 工作簿，按以下顺序梳理并保持原始表可追溯：

## 标准步骤

1. **全量体检**：调用 `excel_inspect_workbook(detail="full")` 获取所有工作表名、行列规模、合并单元格、公式数量与列画像（`profiles`）。
2. **抽样核查脏数据**：对每张表的表头与数据区调用 `excel_read_range`，识别：
   - 合并单元格大标题与空行分隔的多段子表；
   - 含单位/箭头/加号的伪数值文本（不可直接参与 `SUM`/`AVERAGE`）；
   - 缺失的合计行、占比列或跨表关联引用。
3. **多光标协同提示**：阶段性调用 `workspace_focus_viewport` 传入不同的 `cursor_id` / `agent_name` / `color`，让用户在画布上实时看到审计、清洗与汇总建模进度。
4. **无损重组**：
   - 保留原始 Sheet 仅做最小必要的汇总补齐（例如表尾 `=SUM(...)`），或新增标准化总览 Sheet（`excel_modify_structure(action="add_sheet")`）。
   - 使用 `excel_write_table` 一次性写入干净表头、数值清洗列与动态跨表公式（如 `=原始表!C2`、`=C2/$C$11`），启用 `summary_row` 与 `auto_fit_columns`。
5. **公式与数据审计**：
   - 调用 `excel_audit_formulas` 验证 **0 公式错误、0 循环引用**。
   - 调用 `excel_query_and_aggregate` 对总览表做聚合校验（如总时长、均值、高频项计数），确保动态公式计算结果与业务预期一致。
6. **高危保护与汇报**：删除行列、整表或合并结构前注意 SEP-2322 审批提示；完成后输出「原始问题清单 → 梳理动作 → 公式校验结果」摘要。
