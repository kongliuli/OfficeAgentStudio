---
name: word-contract-redline
description: 合同与法务 Word 文档审阅、修订留痕（Track Changes）、条款风险批注与回复闭环流程
apps: [word]
max_rounds: 14
recommended_tools:
  - word_inspect_outline
  - word_read_blocks
  - word_propose_edit
  - word_manage_comments
  - word_search_and_replace
  - word_manage_sections
  - word_resolve_revisions
---

# Word 合同审阅与红线修订（Redline）

按以下顺序执行合同或正式协议的审阅与修订，确保所有修改均保留原生 OOXML 修订留痕（`w:del` / `w:ins`），并严格保护高危条款：

## 标准步骤

1. **摸清结构**：先调用 `word_inspect_outline` 获取章节大纲、表格数量、待处理修订及现有批注。
2. **逐段细读**：使用 `word_read_blocks` 分批读取正文与表格单元格（带 `block_id` 与 `content_hash`）。
3. **术语一致性排查**：使用 `word_search_and_replace(dry_run=true)` 扫描主体名称、币种、日期、违约金等关键术语是否前后一致。
4. **留痕修订**：
   - 修改条款文字一律使用 `word_propose_edit`（传入 `expected_content_hash` 防止并发冲突）。
   - 批量统一术语使用 `word_search_and_replace(dry_run=false)`。
5. **风险批注与沟通**：
   - 对责任上限、单方解约权、知识产权归属、争议管辖等风险点调用 `word_manage_comments` 精准锚定到关键短语。
   - 若需回应已有批注，使用 `word_manage_sections(action="reply_comment")`。
6. **删除保护**：如需删除整段或整表，调用 `word_manage_sections(action="delete_blocks")` 并等待人工通过 SEP-2322 审批。
7. **总结交付**：向用户输出按风险等级分组的修订清单，保留未决修订供人工一键接受或拒绝。
