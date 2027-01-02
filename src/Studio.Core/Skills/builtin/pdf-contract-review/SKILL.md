---
name: pdf-contract-review
description: 审阅合同、协议、保密条款或采购标书 PDF 时使用，提供多文档版本对比、扫描件版面与视觉读页、AcroForm 表单核验与批量填报、风险条款排查、分色高亮批注与脱敏审批提醒 SOP。
apps: [pdf]
triggers: ["合同审阅", "风险条款", "审合同", "合同对比", "版本对比", "扫描件", "批量填表", "批量填报", "contract review", "nda review", "contract diff", "batch fill"]
max_rounds: 14
recommended_tools: [pdf_inspect_structure, pdf_analyze_layout_and_vision, pdf_render_page_image, pdf_compare_documents, pdf_inspect_forms, pdf_batch_fill_forms, pdf_search_text, pdf_read_pages, pdf_annotate_and_highlight, pdf_manage_pages]
---

# PDF 合同审阅、对比与批量填报 SOP

协助用户系统完成合同与协议的**多版本差异审阅**、**扫描件/印章页视觉读页**、**AcroForm 表单核验与批量自动填报**以及**商业/履约/合规风险排查**，形成可执行修改建议与可溯源批注。

## 执行步骤

1. **结构、扫描件与版面诊断**
   - 调用 `pdf_inspect_structure` 查看页数、书签章节与隐写安全告警。
   - 调用 `pdf_analyze_layout_and_vision` 识别是否存在**扫描件/图像为主页面**（文本密度、图像占比）及页面区块（标题、正文、表格、印章 `stamp`、签名 `signature` 与阅读顺序）。
   - 若 `visualReadingRecommended=true` 或存在扫描页/印章签名区，优先调用 `pdf_render_page_image`（可配合返回结果中的 `visualHints.focusCropRegions` 与 `suggestedScale` 做局部高清裁剪）进行多模态视觉读页核对，切勿仅凭空文本层漏审扫描条款或公章签署信息。

2. **多文档版本对比审阅（存在基准版与修订版时）**
   - 若用户提供了基准版合同与对方回传修订版，调用 `pdf_compare_documents` 执行逐页对比，获取新增（`added`）、删除（`removed`）与修改（`modified`）统计、结构化摘要与归一化坐标。
   - 重点复核金额、账期、违约金上限、解约条件、管辖地等核心条款的实质变更，并使用 `pdf_annotate_and_highlight` 在关键差异区域标注风险评级。

3. **AcroForm 表单核验与批量自动填报**
   - 若合同为待填写模板或含签署表单，调用 `pdf_inspect_forms` 探测全部 AcroForm 字段（字段名、类型、候选项、当前值、必填 `required` 与只读状态），检查关键必填项是否留空。
   - 当用户提供多份签约方/标的物清单（JSON 记录数组或 CSV 文本）要求批量生成合同时：
     - 调用 `pdf_batch_fill_forms` 传入 `records` 或 `csv_content`（按需配置 `field_mapping`、`output_prefix`、`filename_field`）。
     - 若需交付不可再编辑的定稿归档件，显式设置 `flatten=true` 将填报内容物理扁平化至页面（支持中文字体渲染）。
     - 核对返回的 `missingRequiredFields`、`unmappedColumns`、`skippedReadOnlyFields` 与 `warnings` 校验报告，并向用户逐项汇报生成结果与异常项。

4. **高风险条款检索与精读**
   - 使用 `pdf_search_text` 快速定位以下高频风险主题：
     - 责任上限 / 免责 / 赔偿（`liability`、`indemnity`、`赔偿`、`违约金`）
     - 付款与账期 / 发票 / 税费（`payment`、`付款`、`账期`、`滞纳金`）
     - 解除与终止 / 自动续约（`termination`、`renewal`、`终止`、`续约`）
     - 知识产权归属与保密（`IP`、`confidential`、`知识产权`、`保密`）
     - 争议解决与管辖地（`arbitration`、`jurisdiction`、`管辖`、`仲裁`）
   - 调用 `pdf_read_pages` 精读命中的条款全文及关联定义节（防止遗漏“除外情形”或附件覆盖条款）。

5. **风险分级与高亮批注**
   - 按风险等级向用户清晰分级：
     - **高风险**：单方无限责任、不对称解约权、缺失付款保护、IP 意外转让、未披露的实质性修订删除
     - **中风险**：模糊交付/验收标准、宽泛保密例外、高额滞纳金、印章或签字区模糊/缺失
     - **低风险**：表述歧义、拼写或编号错漏、空白签字日期或非关键表单项未填
   - 调用 `pdf_annotate_and_highlight` 在对应页面添加高亮批注（简述风险点与修改建议），并填写明确的 `commit_message`。

6. **脱敏与不可逆操作审批提醒**
   - 若用户要求对身份证号、账号、价格等敏感信息执行物理涂黑（`pdf_manage_pages` 的 `redact` 动作）或覆写原件，必须先说明“该操作属于不可逆修改，将触发高危审批确认”，并在用户确认审批后执行；未经确认严禁声称已完成脱敏。

## 输出规范

- 输出结构化风险矩阵表（条款位置/页码、来源[原文/版本差异/扫描视觉]、风险等级、风险摘要、建议修订方向）。
- 若执行了批量表单填报，附带字段映射与校验汇总表（成功/失败数、缺失必填项、输出文档 ID）。
- 明确声明：本分析仅作为办公审阅辅助，不构成正式法律意见。
