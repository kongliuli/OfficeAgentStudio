---
name: pdf-contract-review
description: 审阅合同、协议、保密条款或采购标书 PDF 时使用，提供表单核验、风险条款排查、分色高亮批注与脱敏审批提醒 SOP。
apps: [pdf]
triggers: ["合同审阅", "风险条款", "审合同", "contract review", "nda review"]
max_rounds: 14
recommended_tools: [pdf_inspect_structure, pdf_inspect_forms, pdf_search_text, pdf_read_pages, pdf_annotate_and_highlight, pdf_manage_pages]
---

# PDF 合同审阅 SOP

协助用户系统排查合同与协议中的商业、履约及合规风险，形成可执行修改建议与可溯源批注。

## 执行步骤

1. **结构与表单字段检查**
   - 调用 `pdf_inspect_structure` 查看页数、书签章节与安全告警。
   - 若涉及待填写模板或签署栏，调用 `pdf_inspect_forms` 列出可编辑 AcroForm 字段、类型与候选项，检查是否存在关键空白字段。

2. **高风险条款检索**
   - 使用 `pdf_search_text` 快速定位以下高频风险主题：
     - 责任上限 / 免责 / 赔偿（`liability`、`indemnity`、`赔偿`、`违约金`）
     - 付款与账期 / 发票 / 税费（`payment`、`付款`、`账期`、`滞纳金`）
     - 解除与终止 / 自动续约（`termination`、`renewal`、`终止`、`续约`）
     - 知识产权归属与保密（`IP`、`confidential`、`知识产权`、`保密`）
     - 争议解决与管辖地（`arbitration`、`jurisdiction`、`管辖`、`仲裁`）

3. **重点条款精读**
   - 调用 `pdf_read_pages` 精读命中的条款全文及关联定义节（防止遗漏“除外情形”或附件覆盖条款）。

4. **风险分级与高亮批注**
   - 按风险等级向用户清晰分级：
     - **高风险**：单方无限责任、不对称解约权、缺失付款保护、IP 意外转让
     - **中风险**：模糊交付/验收标准、宽泛保密例外、高额滞纳金
     - **低风险**：表述歧义、拼写或编号错漏、空白签字日期
   - 调用 `pdf_annotate_and_highlight` 在对应页面添加高亮批注（简述风险点与修改建议），并填写明确的 `commit_message`。

5. **脱敏与不可逆操作审批提醒**
   - 若用户要求对身份证号、账号、价格等敏感信息执行物理涂黑（`pdf_manage_pages` 的 `redact` 动作）或删除页面，必须先说明“该操作属于不可逆修改，将触发高危审批确认”，并在用户确认审批后执行；未经确认严禁声称已完成脱敏。

## 输出规范

- 输出结构化风险矩阵表（条款位置/页码、风险等级、风险摘要、建议修订方向）。
- 明确声明：本分析仅作为办公审阅辅助，不构成正式法律意见。
