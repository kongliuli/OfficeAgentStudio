using System.Text.Json.Nodes;

namespace Studio.Host.Mcp;

public static partial class McpToolRegistry
{
    static partial void AppendWordDeepTools(JsonArray target)
    {
        const string json = """
        [
          {
            "name": "word_format_blocks",
            "title": "Format Word Paragraphs, Headings, Lists, and Runs",
            "description": "Apply paragraph-level and run-level formatting to one or more block_id anchors (Heading1-Heading6/Normal style, alignment, native bullet/decimal lists, spacing, shading, bold, italic, underline, strike, font family/size, text color) and record hot/cold commits.",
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
                "block_ids": {
                  "type": "array",
                  "minItems": 1,
                  "items": { "type": "string", "minLength": 1 },
                  "description": "Target block_id values such as ['p_001', 'p_002'] or table cell IDs."
                },
                "style_id": { "type": "string", "description": "Optional paragraph style ID such as Heading1, Heading2, Heading3, or Normal." },
                "alignment": { "type": "string", "enum": ["left", "center", "right", "justify"] },
                "list_kind": { "type": "string", "enum": ["bullet", "decimal", "none"] },
                "list_level": { "type": "integer", "minimum": 0, "maximum": 8 },
                "bold": { "type": "boolean" },
                "italic": { "type": "boolean" },
                "underline": { "type": "boolean" },
                "strike": { "type": "boolean" },
                "font_size_pt": { "type": "number", "minimum": 6, "maximum": 96 },
                "color_hex": { "type": "string", "description": "Hex text color such as #0B57D0." },
                "font_name": { "type": "string", "description": "Font family name applied to ASCII/EastAsia/HighAnsi." },
                "shading_hex": { "type": "string", "description": "Paragraph background shading hex such as #F0F4F9." },
                "space_before_pt": { "type": "number", "minimum": 0, "maximum": 200 },
                "space_after_pt": { "type": "number", "minimum": 0, "maximum": 200 },
                "line_spacing": { "type": "number", "minimum": 0.8, "maximum": 3.0 },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "block_ids"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_manage_table",
            "title": "Manage Word Tables (Inspect, Rows, Columns, Cells, Merge, Style, Delete)",
            "description": "Inspect or deeply edit native OOXML Word tables: add/delete rows or columns, update cell text, merge cell rectangles (GridSpan/VerticalMerge), apply borders/header shading/column widths, or delete a table. Action 'delete_table' triggers SEP-2322 human approval.",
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
                  "enum": ["inspect", "add_row", "delete_row", "add_column", "delete_column", "update_cell", "merge_cells", "style_table", "delete_table"]
                },
                "table_id": { "type": "string", "description": "Target table ID like tbl_001 (defaults to tbl_001 when omitted)." },
                "row_index": { "type": "integer", "minimum": 1 },
                "column_index": { "type": "integer", "minimum": 1 },
                "end_row_index": { "type": "integer", "minimum": 1 },
                "end_column_index": { "type": "integer", "minimum": 1 },
                "cell_text": { "type": "string" },
                "row_values": { "type": "array", "items": { "type": "string" } },
                "column_values": { "type": "array", "items": { "type": "string" } },
                "border_color_hex": { "type": "string" },
                "header_fill_hex": { "type": "string" },
                "bold_header": { "type": "boolean" },
                "column_widths_in": { "type": "array", "items": { "type": "number", "minimum": 0.25 } },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_manage_sections",
            "title": "Manage Word Sections, Headers/Footers, Properties, Block Deletion, Comments, and Markdown Export",
            "description": "Inspect or edit document-level settings and lifecycle: headers/footers with native PAGE numbering, page setup (A4/Letter/Legal, orientation, margins), metadata properties, delete blocks/tables (triggers SEP-2322 human approval), reply/delete comments, or export clean Markdown.",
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
                  "enum": ["inspect", "export_markdown", "set_header_footer", "set_page_setup", "set_properties", "delete_blocks", "delete_comment", "reply_comment"]
                },
                "header_text": { "type": "string" },
                "footer_text": { "type": "string" },
                "include_page_number": { "type": "boolean" },
                "page_size": { "type": "string", "enum": ["a4", "letter", "legal"] },
                "orientation": { "type": "string", "enum": ["portrait", "landscape"] },
                "margin_top_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
                "margin_bottom_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
                "margin_left_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
                "margin_right_in": { "type": "number", "minimum": 0.1, "maximum": 4.0 },
                "title": { "type": "string" },
                "subject": { "type": "string" },
                "creator": { "type": "string" },
                "keywords": { "type": "string" },
                "delete_block_ids": {
                  "type": "array",
                  "items": { "type": "string", "minLength": 1 },
                  "description": "Block or table IDs to delete (e.g. ['p_003', 'tbl_001']). Triggers SEP-2322 approval."
                },
                "comment_id": { "type": "string" },
                "reply_text": { "type": "string" },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "word_insert_media",
            "title": "Insert Embedded Image into Word Document",
            "description": "Insert a Base64-encoded PNG or JPEG image (<= 15 MB) as an inline OOXML Drawing with optional aspect-preserving width/height, alt text, and caption paragraph, anchored before/after a target block_id.",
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
                "base64_data": { "type": "string", "minLength": 1, "description": "Raw Base64 or data URL of PNG/JPEG image." },
                "content_type": { "type": "string", "description": "Optional MIME hint such as image/png or image/jpeg." },
                "anchor_block_id": { "type": "string", "description": "Optional block_id to insert before/after; omit to append." },
                "position": { "type": "string", "enum": ["before", "after"], "default": "after" },
                "width_in": { "type": "number", "minimum": 0.25, "maximum": 6.5 },
                "height_in": { "type": "number", "minimum": 0.2, "maximum": 9.0 },
                "alt_text": { "type": "string" },
                "caption": { "type": "string" },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "base64_data"],
              "additionalProperties": false
            }
          }
        ]
        """;

        var parsed = JsonNode.Parse(json)?.AsArray();
        if (parsed is null) return;
        foreach (var node in parsed)
        {
            target.Add(node!.DeepClone());
        }
    }
}
