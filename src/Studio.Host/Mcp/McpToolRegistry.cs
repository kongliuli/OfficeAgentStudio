using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio.Host.Mcp;

public static partial class McpToolRegistry
{
    private static readonly Lazy<JsonArray> CachedV01Tools = new(BuildV01Tools);
    private static readonly Lazy<JsonArray> CachedWordTools = new(BuildWordTools);
    private static readonly Lazy<JsonArray> CachedPdfTools = new(BuildPdfTools);
    private static readonly Lazy<JsonArray> CachedPptTools = new(BuildPptTools);

    static partial void AppendSkillTools(JsonArray target);
    static partial void AppendWordDeepTools(JsonArray target);
    static partial void AppendPdfDeepTools(JsonArray target);
    static partial void AppendPptDeepTools(JsonArray target);

    public static JsonArray GetV01Tools(bool includeExcel = true) =>
        GetTools(includeExcel, includeWord: false, includePdf: false, includePpt: false);

    public static JsonArray GetTools(
        bool includeExcel = true,
        bool includeWord = true,
        bool includePdf = false,
        bool includePpt = false)
    {
        var result = new JsonArray();
        var v01 = CachedV01Tools.Value;

        var v01Limit = includeExcel ? v01.Count : Math.Min(4, v01.Count);
        for (var i = 0; i < v01Limit; i++)
        {
            result.Add(v01[i]!.DeepClone());
        }

        AppendSkillTools(result);

        if (includeWord)
        {
            foreach (var node in CachedWordTools.Value)
            {
                result.Add(node!.DeepClone());
            }
            AppendWordDeepTools(result);
        }

        if (includePdf)
        {
            foreach (var node in CachedPdfTools.Value)
            {
                result.Add(node!.DeepClone());
            }
            AppendPdfDeepTools(result);
        }

        if (includePpt)
        {
            foreach (var node in CachedPptTools.Value)
            {
                result.Add(node!.DeepClone());
            }
            AppendPptDeepTools(result);
        }

        return result;
    }

    /// <summary>
    /// 按当前工作区激活的文档类型动态装配工具集（excel / word / pdf / ppt），默认包含全部已注册格式。
    /// 单文档严格控制在 8-10 个工具，跨双文档（如 PDF+Excel / PDF+PPT）控制在 13-15 个工具以内。
    /// </summary>
    public static JsonArray GetToolsForKinds(IEnumerable<string>? activeDocumentKinds)
    {
        if (activeDocumentKinds is null)
        {
            return GetTools(includeExcel: true, includeWord: true, includePdf: true, includePpt: true);
        }

        var normalized = new HashSet<string>(
            activeDocumentKinds
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);

        if (normalized.Count == 0 || normalized.Contains("all"))
        {
            return GetTools(includeExcel: true, includeWord: true, includePdf: true, includePpt: true);
        }

        var includeExcel = normalized.Contains("excel") || normalized.Contains("xlsx") || normalized.Contains("sheets");
        var includeWord = normalized.Contains("word") || normalized.Contains("docx");
        var includePdf = normalized.Contains("pdf");
        var includePpt = normalized.Contains("ppt") || normalized.Contains("pptx") || normalized.Contains("slides");

        return GetTools(includeExcel, includeWord, includePdf, includePpt);
    }

    private static JsonArray BuildV01Tools()
    {
        const string json = """
        [
          {
            "name": "workspace_list_documents",
            "title": "List Workspace Documents",
            "description": "List all open documents, active Office-Git branch, HEAD commit ID, and readonly lock status in a workspace.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1, "description": "Explicit workspace identifier (stateless MCP 2026-07-28)." },
                "branch_id": { "type": "string", "minLength": 1, "description": "Optional branch override; defaults to workspace active branch." }
              },
              "required": ["workspace_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "workspace_focus_viewport",
            "title": "Focus Visual Viewport",
            "description": "Smoothly scroll the studio canvas to a target anchor and display a color-coded AI cursor with a live status pill without mutating document data. Supports multi-cursor focus, single-cursor clear, and workspace clear_all.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "action": { "type": "string", "enum": ["focus", "clear", "clear_all"], "default": "focus" },
                "sheet_name": { "type": "string", "description": "Worksheet name to activate." },
                "anchor": { "type": "string", "minLength": 1, "description": "Target A1 range such as A1:F20." },
                "phase": { "type": "string", "enum": ["reading", "staging", "executing", "error"] },
                "status_label": { "type": "string", "minLength": 1, "maxLength": 80 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64, "description": "Optional multi-cursor identity for concurrent agents." },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48, "description": "Optional display name shown beside the cursor." },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$", "description": "Optional hex color for this cursor." },
                "ttl_ms": { "type": "integer", "minimum": 1000, "maximum": 120000, "default": 25000 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "git_checkpoint_or_branch",
            "title": "Create Checkpoint or Branch",
            "description": "Create a named Office-Git checkpoint commit, fork a new branch from any historical commit, or switch active branches.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "action": { "type": "string", "enum": ["checkpoint", "create_branch", "switch_branch"] },
                "message": { "type": "string", "maxLength": 200 },
                "target_branch": { "type": "string", "pattern": "^[a-zA-Z0-9._/-]{1,64}$" },
                "from_commit_id": { "type": "string" }
              },
              "required": ["workspace_id", "branch_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "git_diff_and_rollback",
            "title": "Semantic Diff and Rollback",
            "description": "Compute a structured semantic diff between two commits, or roll back the active branch HEAD to base_commit_id when mode is rollback and confirm_rollback is true.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "mode": { "type": "string", "enum": ["diff", "rollback"] },
                "base_commit_id": { "type": "string", "minLength": 1 },
                "target_commit_id": { "type": "string" },
                "confirm_rollback": { "type": "boolean", "default": false }
              },
              "required": ["workspace_id", "branch_id", "mode", "base_commit_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_inspect_workbook",
            "title": "Inspect Excel Workbook Skeleton",
            "description": "Return worksheet list, named ranges, formula counts, merged ranges, column profiles, complexity warnings, and SheetCompressor-compressed layout skeletons.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "detail": { "type": "string", "enum": ["skeleton", "sample"], "default": "skeleton" },
                "sheet_names": { "type": "array", "items": { "type": "string", "minLength": 1 } },
                "max_sample_rows": { "type": "integer", "minimum": 1, "maximum": 30, "default": 5 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "detail"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_read_range",
            "title": "Read Excel Range",
            "description": "Read values, formulas, and number/style formats from an A1 range with cursor pagination while highlighting the region with a live reading cursor.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
                "include_formulas": { "type": "boolean", "default": true },
                "include_formats": { "type": "boolean", "default": false },
                "cursor": { "type": "string" },
                "page_size": { "type": "integer", "minimum": 1, "maximum": 500, "default": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_apply_edits",
            "title": "Apply Batch Excel Edits",
            "description": "Atomically write single-cell edits and/or 2D range_writes with formulas, cell styles, and column widths in one batch. Forces full formula recalculation and returns evaluated values plus any #REF!/#DIV/0! diagnostics for self-healing.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "edits": {
                  "type": "array",
                  "minItems": 1,
                  "maxItems": 500,
                  "items": {
                    "type": "object",
                    "properties": {
                      "a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
                      "value": { "type": ["string", "number", "boolean", "null"] },
                      "formula": { "type": "string", "pattern": "^=.*$" },
                      "style": {
                        "type": "object",
                        "properties": {
                          "bold": { "type": "boolean" },
                          "italic": { "type": "boolean" },
                          "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                          "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                          "number_format": { "type": "string" },
                          "horizontal_align": { "type": "string", "enum": ["left", "center", "right"] },
                          "wrap_text": { "type": "boolean" },
                          "font_size": { "type": "integer", "minimum": 8, "maximum": 72 }
                        },
                        "additionalProperties": false
                      }
                    },
                    "required": ["a1"],
                    "additionalProperties": false
                  }
                },
                "range_writes": {
                  "type": "array",
                  "minItems": 1,
                  "maxItems": 50,
                  "items": {
                    "type": "object",
                    "properties": {
                      "start_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
                      "values": {
                        "type": "array",
                        "minItems": 1,
                        "items": {
                          "type": "array",
                          "items": { "type": ["string", "number", "boolean", "null"] }
                        }
                      },
                      "style": {
                        "type": "object",
                        "properties": {
                          "bold": { "type": "boolean" },
                          "italic": { "type": "boolean" },
                          "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                          "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                          "number_format": { "type": "string" },
                          "horizontal_align": { "type": "string", "enum": ["left", "center", "right"] },
                          "wrap_text": { "type": "boolean" },
                          "font_size": { "type": "integer", "minimum": 8, "maximum": 72 }
                        },
                        "additionalProperties": false
                      }
                    },
                    "required": ["start_a1", "values"],
                    "additionalProperties": false
                  }
                },
                "column_widths": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "column_letter": { "type": "string", "pattern": "^[A-Za-z]{1,3}$" },
                      "width_px": { "type": "integer", "minimum": 24, "maximum": 600 }
                    },
                    "required": ["column_letter", "width_px"],
                    "additionalProperties": false
                  }
                },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_modify_structure",
            "title": "Modify Worksheet Structure",
            "description": "Insert or delete rows/columns (using 1-based indices), manage sheets (including copy_sheet), merge/unmerge cells, or freeze panes. Automatically checks adjacent SUM/aggregation formulas for unexpanded ranges.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "action": {
                  "type": "string",
                  "enum": ["insert_rows", "delete_rows", "insert_columns", "delete_columns", "add_sheet", "delete_sheet", "rename_sheet", "copy_sheet", "merge_cells", "unmerge_cells", "freeze_panes"]
                },
                "sheet_name": { "type": "string", "minLength": 1 },
                "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
                "index_1based": { "type": "integer", "minimum": 1 },
                "count": { "type": "integer", "minimum": 1, "maximum": 200, "default": 1 },
                "new_sheet_name": { "type": "string", "minLength": 1, "maxLength": 31 },
                "target_sheet_name": { "type": "string", "minLength": 1, "maxLength": 31 },
                "freeze_rows": { "type": "integer", "minimum": 0, "maximum": 50 },
                "freeze_columns": { "type": "integer", "minimum": 0, "maximum": 20 },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action", "sheet_name"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_manage_visuals",
            "title": "Manage Conditional Formatting and Validation",
            "description": "Apply or clear conditional formatting rules and cell data validation rules on an A1 range.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
                "operation": { "type": "string", "enum": ["set_conditional_format", "set_data_validation", "clear_rules"] },
                "conditional_rule": {
                  "type": "object",
                  "properties": {
                    "kind": { "type": "string", "enum": ["highlight_errors", "greater_than", "less_than", "color_scale", "data_bar"] },
                    "threshold": { "type": "number" },
                    "fill_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" },
                    "font_color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
                  },
                  "required": ["kind"],
                  "additionalProperties": false
                },
                "validation_rule": {
                  "type": "object",
                  "properties": {
                    "kind": { "type": "string", "enum": ["list", "number_range"] },
                    "allowed_values": { "type": "array", "items": { "type": "string" }, "minItems": 1 },
                    "min": { "type": "number" },
                    "max": { "type": "number" }
                  },
                  "required": ["kind"],
                  "additionalProperties": false
                },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1", "operation"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_audit_formulas",
            "title": "Audit Formulas and Dependencies",
            "description": "Scan the workbook or range for formula errors (#REF!, #DIV/0!, #VALUE!, #NAME?, #N/A) and circular references, and optionally trace precedents and dependents.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string" },
                "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
                "trace_cell_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$" },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_query_and_aggregate",
            "title": "Query, Filter, and Aggregate Excel Table",
            "description": "Filter rows by column conditions, sort, or group-by aggregate (sum/avg/count/min/max) on a worksheet range without dumping thousands of rows into context.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "header_row": { "type": "integer", "minimum": 1, "default": 1 },
                "where": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "column": { "type": "string", "minLength": 1 },
                      "op": { "type": "string", "enum": ["eq", "neq", "gt", "gte", "lt", "lte", "contains"] },
                      "value": { "type": ["string", "number", "boolean"] }
                    },
                    "required": ["column", "op", "value"],
                    "additionalProperties": false
                  }
                },
                "group_by": { "type": "string" },
                "aggregations": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "column": { "type": "string", "minLength": 1 },
                      "func": { "type": "string", "enum": ["sum", "avg", "count", "min", "max"] }
                    },
                    "required": ["column", "func"],
                    "additionalProperties": false
                  }
                },
                "sort_by": { "type": "string" },
                "sort_desc": { "type": "boolean", "default": false },
                "limit": { "type": "integer", "minimum": 1, "maximum": 100, "default": 30 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_search_and_replace",
            "title": "Search and Replace Across Excel Workbook",
            "description": "Search text or regex across values, formulas, or both in one or all worksheets and optionally replace atomically. Set dry_run=true to search only.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "description": "Optional sheet filter; omit to search all sheets." },
                "query": { "type": "string", "minLength": 1 },
                "replace_with": { "type": "string" },
                "search_in": { "type": "string", "enum": ["values", "formulas", "both"], "default": "values" },
                "use_regex": { "type": "boolean", "default": false },
                "case_sensitive": { "type": "boolean", "default": false },
                "dry_run": { "type": "boolean", "default": true },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "query"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_write_table",
            "title": "Write Structured Table with Optional Summary Row",
            "description": "Write headers, 2D rows, optional formula summary row (SUM/AVG/COUNT/MIN/MAX), header styling, and auto-fit column widths in a single atomic batch.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "start_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*$", "default": "A1" },
                "headers": {
                  "type": "array",
                  "minItems": 1,
                  "items": { "type": "string" }
                },
                "rows": {
                  "type": "array",
                  "items": {
                    "type": "array",
                    "items": { "type": ["string", "number", "boolean", "null"] }
                  }
                },
                "summary_row": {
                  "type": "object",
                  "properties": {
                    "label": { "type": "string" },
                    "metrics": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "properties": {
                          "column": { "type": "string", "minLength": 1 },
                          "func": { "type": "string", "enum": ["sum", "avg", "count", "min", "max"] }
                        },
                        "required": ["column", "func"],
                        "additionalProperties": false
                      }
                    }
                  },
                  "additionalProperties": false
                },
                "style_header": { "type": "boolean", "default": true },
                "auto_fit_columns": { "type": "boolean", "default": true },
                "create_sheet_if_missing": { "type": "boolean", "default": true },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "headers", "rows"],
              "additionalProperties": false
            }
          },
          {
            "name": "excel_transform_range",
            "title": "Transform Excel Range (Sort, Dedupe, Fill Down, Clear, Auto-Fit)",
            "description": "Perform common range transformations atomically: sort rows, deduplicate rows, fill down first row values/formulas with relative reference shifting, clear contents, or auto-fit column widths.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "sheet_name": { "type": "string", "minLength": 1 },
                "range_a1": { "type": "string", "pattern": "^[A-Za-z]{1,3}[1-9][0-9]*(:[A-Za-z]{1,3}[1-9][0-9]*)?$" },
                "operation": {
                  "type": "string",
                  "enum": ["sort", "deduplicate", "fill_down", "clear_contents", "auto_fit_columns"]
                },
                "has_header": { "type": "boolean", "default": true },
                "sort_by": { "type": "string" },
                "sort_desc": { "type": "boolean", "default": false },
                "dedupe_columns": { "type": "array", "items": { "type": "string", "minLength": 1 } },
                "commit_message": { "type": "string", "maxLength": 200 },
                "cursor_id": { "type": "string", "minLength": 1, "maxLength": 64 },
                "agent_name": { "type": "string", "minLength": 1, "maxLength": 48 },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$" }
              },
              "required": ["workspace_id", "branch_id", "document_id", "sheet_name", "range_a1", "operation"],
              "additionalProperties": false
            }
          }
        ]
        """;

        return JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP v0.1 tool definitions.");
    }

    private static JsonArray BuildWordTools()
    {
        const string json = """
        [
          {
            "name": "word_inspect_outline",
            "title": "Inspect Word Outline and Revisions",
            "description": "Return heading outline with deterministic block_id anchors, block/table counts, pending tracked revisions, and comments.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_read_blocks",
            "title": "Read Word Blocks",
            "description": "Read deterministic paragraph and table cell blocks starting from an optional block_id, including inline formatting and pending revisions.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "start_block_id": { "type": "string", "description": "Optional starting block_id such as p_001 or tbl_001_r1_c2." },
                "max_blocks": { "type": "integer", "minimum": 1, "maximum": 200, "default": 50 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_propose_edit",
            "title": "Propose Tracked Word Edit",
            "description": "Propose a text edit using native OOXML Tracked Changes (w:del and w:ins) on a target block_id while preserving run formatting. Records both hot SQLite snapshot and cold Git commit.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "block_id": { "type": "string", "minLength": 1, "description": "Target block_id from word_inspect_outline or word_read_blocks." },
                "find_text": { "type": "string", "description": "Exact anchor text to replace; empty string appends at end of paragraph." },
                "replace_text": { "type": "string", "description": "Replacement text to insert as w:ins; empty string deletes find_text." },
                "expected_content_hash": { "type": "string", "description": "Optional optimistic concurrency guard hash from word_read_blocks." },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "block_id", "find_text", "replace_text"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_manage_comments",
            "title": "Add Word Review Comment",
            "description": "Attach a native OOXML review comment anchored to a block_id or specific text span inside the block.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "block_id": { "type": "string", "minLength": 1 },
                "comment_text": { "type": "string", "minLength": 1 },
                "anchor_text": { "type": "string", "description": "Optional text span inside block_id to wrap with commentRangeStart/End." },
                "author": { "type": "string", "default": "agent:mcp" },
                "initials": { "type": "string", "maxLength": 6 },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "block_id", "comment_text"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_resolve_revisions",
            "title": "Accept or Reject Word Revisions",
            "description": "Accept or reject specific revision IDs (or all pending revisions when revision_ids is omitted) and record hot/cold commits.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "accept": { "type": "boolean", "description": "True to accept revisions, false to reject them." },
                "revision_ids": {
                  "type": "array",
                  "items": { "type": "string", "minLength": 1 },
                  "description": "Optional list of revision IDs; omit to resolve all pending revisions."
                },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "accept"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_search_and_replace",
            "title": "Batch Search and Tracked Replace in Word",
            "description": "Search paragraphs and table cells by text and optionally replace all matches using native OOXML Tracked Changes (w:del/w:ins). Set dry_run=true to search only.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "query": { "type": "string", "minLength": 1 },
                "replace_with": { "type": "string" },
                "case_sensitive": { "type": "boolean", "default": false },
                "dry_run": { "type": "boolean", "default": true },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "query"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_insert_structure",
            "title": "Insert Word Heading, Paragraph, List, or Table",
            "description": "Insert a new heading (H1-H3), paragraph, bullet list, table, or page break before/after a target block_id (or at document end) and record hot/cold commits.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "kind": { "type": "string", "enum": ["heading1", "heading2", "heading3", "paragraph", "bullets", "table", "page_break"] },
                "anchor_block_id": { "type": "string", "description": "Optional target block_id; omit to append at end of document." },
                "position": { "type": "string", "enum": ["before", "after"], "default": "after" },
                "text": { "type": "string" },
                "items": { "type": "array", "items": { "type": "string" } },
                "table_rows": { "type": "array", "items": { "type": "array", "items": { "type": "string" } } },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "kind"],
              "additionalProperties": false
            }
          }
        ]
        """;

        return JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP Word tool definitions.");
    }

    private static JsonArray BuildPdfTools()
    {
        const string json = """
        [
          {
            "name": "pdf_inspect_structure",
            "title": "Inspect PDF Structure and Security Alerts",
            "description": "Return PDF page count, metadata, bookmark outline, existing annotations, and hidden-text prompt injection alerts.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_read_pages",
            "title": "Read PDF Pages with Normalized BBox",
            "description": "Extract structured text blocks with top-left normalized [x0, y0, x1, y1] coordinates (0.0-1.0), strip hidden prompt-injection text by default, and push live reading highlight boxes to the canvas.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "start_page": { "type": "integer", "minimum": 1, "default": 1 },
                "end_page": { "type": "integer", "minimum": 1 },
                "strip_hidden_text": { "type": "boolean", "default": true }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_annotate_and_highlight",
            "title": "Annotate and Highlight PDF Region",
            "description": "Add a persistent highlight, underline, or sticky note at a top-left normalized [x0, y0, x1, y1] bounding box on a PDF page, record a hot snapshot commit, and sync the visual overlay.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": false,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "page_number": { "type": "integer", "minimum": 1 },
                "kind": { "type": "string", "enum": ["highlight", "underline", "note"], "default": "highlight" },
                "bbox": {
                  "type": "object",
                  "properties": {
                    "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y1": { "type": "number", "minimum": 0, "maximum": 1 }
                  },
                  "required": ["x0", "y0", "x1", "y1"],
                  "additionalProperties": false
                },
                "color": { "type": "string", "pattern": "^#[0-9A-Fa-f]{6}$", "default": "#FACC15" },
                "note": { "type": "string", "maxLength": 1000 },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "page_number", "bbox"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_fill_form_or_organize",
            "title": "Fill PDF Form or Organize Pages",
            "description": "Fill interactive PDF form fields or reorder/extract pages (1-based indices) and record a hot snapshot commit. For heavy reflow editing, convert to Word instead.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "action": { "type": "string", "enum": ["fill_form", "reorder_pages", "extract_pages"] },
                "form_fields": {
                  "type": "object",
                  "additionalProperties": { "type": "string" }
                },
                "page_order": {
                  "type": "array",
                  "items": { "type": "integer", "minimum": 1 },
                  "minItems": 1
                },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_search_text",
            "title": "Search Text Across PDF Pages",
            "description": "Search keywords or regex across all PDF pages (skipping hidden prompt-injection text) and return page numbers, context snippets, and normalized [x0, y0, x1, y1] bounding boxes.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "query": { "type": "string", "minLength": 1 },
                "use_regex": { "type": "boolean", "default": false },
                "case_sensitive": { "type": "boolean", "default": false },
                "max_results": { "type": "integer", "minimum": 1, "maximum": 100, "default": 30 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "query"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_extract_tables",
            "title": "Extract Structured Tables from PDF",
            "description": "Detect and extract tabular rows and columns from specified PDF pages using word coordinate clustering, returning structured 2D arrays and Markdown tables.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "start_page": { "type": "integer", "minimum": 1, "default": 1 },
                "end_page": { "type": "integer", "minimum": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          }
        ]
        """;

        return JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP PDF tool definitions.");
    }

    private static JsonArray BuildPptTools()
    {
        const string json = """
        [
          {
            "name": "ppt_inspect_deck",
            "title": "Inspect PPTX Deck Outline",
            "description": "Return slide count, aspect ratio, available SlideLayouts, per-slide titles/shape counts, speaker notes presence, and layout warnings.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_read_slide",
            "title": "Read PPTX Slide Shapes and Notes",
            "description": "Read a single slide's deterministic shape_id/table elements with top-left normalized [x0, y0, x1, y1] coordinates (0.0-1.0), font metadata, speaker notes, and layout warnings.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "slide_number": { "type": "integer", "minimum": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "slide_number"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_edit_slide_content",
            "title": "Edit PPTX Slide Shape, Table Cell, or Notes",
            "description": "Update an existing shape_id (e.g. s01_sh002) or table cell (s02_tbl001_r2_c3), update speaker notes, or insert a new textbox at a normalized bbox. Returns layout_warnings (overflow/overlap) and records hot/cold Git commits.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "slide_number": { "type": "integer", "minimum": 1 },
                "shape_id": { "type": "string", "description": "Target shape_id (s01_sh002) or table cell (s02_tbl001_r2_c3)." },
                "new_text": { "type": "string" },
                "notes_text": { "type": "string", "description": "When provided, updates speaker notes for this slide." },
                "font_size_pt": { "type": "number", "minimum": 6, "maximum": 144 },
                "bold": { "type": "boolean" },
                "expected_content_hash": { "type": "string" },
                "insert_box": {
                  "type": "object",
                  "properties": {
                    "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y1": { "type": "number", "minimum": 0, "maximum": 1 }
                  },
                  "required": ["x0", "y0", "x1", "y1"],
                  "additionalProperties": false
                },
                "insert_name": { "type": "string" },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "slide_number"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_manage_slides",
            "title": "Clone, Reorder, or Delete PPTX Slides",
            "description": "Clone an existing slide preserving its SlideLayout, reorder slides, or delete a slide (delete_slide triggers SEP-2322 human approval).",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "action": { "type": "string", "enum": ["clone_slide", "reorder_slides", "delete_slide"] },
                "source_slide_number": { "type": "integer", "minimum": 1 },
                "insert_at_slide_number": { "type": "integer", "minimum": 1 },
                "delete_slide_number": { "type": "integer", "minimum": 1 },
                "slide_order": {
                  "type": "array",
                  "items": { "type": "integer", "minimum": 1 },
                  "minItems": 1
                },
                "new_title": { "type": "string" },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_audit_layout",
            "title": "Audit PPTX Layout for Overflow and Overlaps",
            "description": "Scan all slides in the presentation for estimated text overflow, shape overlaps, and unfilled placeholder text.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_read_slides_batch",
            "title": "Batch Read Multiple PPTX Slides",
            "description": "Read text, titles, tables, and speaker notes from multiple slides (or the entire deck in compact mode) in one single call—ideal for summarizing large presentations.",
            "annotations": {
              "readOnlyHint": true,
              "destructiveHint": false,
              "idempotentHint": true,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "slide_numbers": {
                  "type": "array",
                  "items": { "type": "integer", "minimum": 1 },
                  "description": "Optional list of 1-based slide numbers; omit to read from start_slide to end_slide."
                },
                "start_slide": { "type": "integer", "minimum": 1, "default": 1 },
                "end_slide": { "type": "integer", "minimum": 1 },
                "include_notes": { "type": "boolean", "default": true }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_search_and_replace",
            "title": "Batch Search and Replace Across PPTX Deck",
            "description": "Search text across all slides (shapes, grouped shapes, and tables) and optionally replace all occurrences in one atomic version layer. Set dry_run=true to search only.",
            "annotations": {
              "readOnlyHint": false,
              "destructiveHint": true,
              "idempotentHint": false,
              "openWorldHint": false
            },
            "inputSchema": {
              "type": "object",
              "properties": {
                "workspace_id": { "type": "string", "minLength": 1 },
                "branch_id": { "type": "string", "minLength": 1 },
                "document_id": { "type": "string", "minLength": 1 },
                "query": { "type": "string", "minLength": 1 },
                "replace_with": { "type": "string" },
                "case_sensitive": { "type": "boolean", "default": false },
                "dry_run": { "type": "boolean", "default": true },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "query"],
              "additionalProperties": false
            }
          }
        ]
        """;

        return JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP PPT tool definitions.");
    }
}
