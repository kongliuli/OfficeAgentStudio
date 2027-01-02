---
name: word-report-formatter
description: 商务与技术 Word 报告排版规范化流程，涵盖标题层级、列表、表格美化、页眉页脚、页面设置与 Markdown 导出
apps: [word]
max_rounds: 14
recommended_tools:
  - word_inspect_outline
  - word_read_blocks
  - word_format_blocks
  - word_insert_structure
  - word_manage_table
  - word_manage_sections
  - word_insert_media
---

# Word 报告排版与美化规范

将草稿或杂乱的 `.docx` 整理为结构清晰、符合商务审阅标准的正式报告：

## 标准步骤

1. **结构体检**：调用 `word_inspect_outline` 与 `word_manage_sections(action="inspect")`，了解当前标题层级、页面大小、页边距、字数与页眉页脚状态。
2. **标题与段落层级**：使用 `word_format_blocks` 统一 `Heading1`/`Heading2`/`Heading3` 层级、正文行距（建议 `1.25`–`1.5`）、段后间距（`6`–`8pt`）与对齐方式；将并列要点转为原生项目符号或编号列表（`list_kind="bullet" | "decimal"`）。
3. **表格规整**：
   - 调用 `word_manage_table(action="inspect")` 核查行列与内容；
   - 按需执行 `add_row` / `update_cell` / `merge_cells`；
   - 通过 `style_table` 统一边框色（如 `#CBD5E1`）、表头底色（如 `#EEF4FF`）与加粗表头（`bold_header=true`）。
4. **版面与页眉页脚**：
   - 调用 `word_manage_sections(action="set_page_setup")` 确认纸张（`a4` / `letter`）、方向与合理页边距；
   - 调用 `word_manage_sections(action="set_header_footer", include_page_number=true)` 补齐文档标题页眉与带原生 `PAGE` 页码的页脚；
   - 必要时调用 `set_properties` 补全标题、作者与关键词。
5. **配图与导出核对**：如需插图使用 `word_insert_media`（附带图注 `caption`）；完成后可调用 `word_manage_sections(action="export_markdown")` 快速校验全文层级与表格是否整洁。
