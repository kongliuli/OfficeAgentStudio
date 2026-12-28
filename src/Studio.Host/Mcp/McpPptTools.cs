using System.Text.Json.Nodes;

namespace Studio.Host.Mcp;

public static partial class McpToolRegistry
{
    static partial void AppendPptDeepTools(JsonArray target)
    {
        const string json = """
        [
          {
            "name": "ppt_create_slide",
            "title": "Create Slide From Layout",
            "description": "Create a new slide from a matching SlideLayout (or Title/Content fallback), fill title/subtitle/body placeholders and speaker notes, and record hot/cold Git commits.",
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
                "layout_name": { "type": "string" },
                "insert_at_slide_number": { "type": "integer", "minimum": 1 },
                "title": { "type": "string" },
                "body": { "type": "string" },
                "subtitle": { "type": "string" },
                "notes_text": { "type": "string" },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_manage_shapes",
            "title": "Add, Move, Resize, Style, Order, or Delete Shapes",
            "description": "Manage shapes on a slide including inside grouped shapes (add rect/roundRect/textbox/ellipse, move_resize, style, bring_to_front, send_to_back, delete, clear_all). delete and clear_all require SEP-2322 human approval.",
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
                "action": {
                  "type": "string",
                  "enum": ["add", "move_resize", "style", "delete", "bring_to_front", "send_to_back", "clear_all"]
                },
                "shape_id": { "type": "string" },
                "shape_kind": { "type": "string", "enum": ["rect", "roundRect", "textbox", "ellipse"] },
                "name": { "type": "string" },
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
                "text": { "type": "string" },
                "fill_color_hex": { "type": "string" },
                "border_color_hex": { "type": "string" },
                "border_width_pt": { "type": "number", "minimum": 0.25, "maximum": 20 },
                "text_color_hex": { "type": "string" },
                "font_size_pt": { "type": "number", "minimum": 6, "maximum": 144 },
                "bold": { "type": "boolean" },
                "align": { "type": "string", "enum": ["left", "center", "right", "justify"] },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_manage_media",
            "title": "Insert or Replace Slide Images",
            "description": "Insert or replace an image on a slide from base64-encoded PNG/JPEG/GIF/WebP bytes (<= 10 MB; validates magic bytes, rejects external URIs) while preserving aspect ratio.",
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
                "slide_number": { "type": "integer", "minimum": 1 },
                "action": { "type": "string", "enum": ["insert", "replace"] },
                "base64_data": { "type": "string", "minLength": 1 },
                "content_type": { "type": "string" },
                "target_shape_id": { "type": "string" },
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
                "name": { "type": "string" },
                "preserve_aspect_ratio": { "type": "boolean", "default": true },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action", "base64_data"],
              "additionalProperties": false
            }
          },
          {
            "name": "ppt_manage_tables_and_charts",
            "title": "Manage Native PPTX Tables and Charts",
            "description": "Create and mutate native OpenXML tables (create_table, set_table_cell, add_table_row, delete_table_row, add_table_column, delete_table_column) and native OOXML charts (create_chart, read_chart, update_chart_data for column/bar/line/pie).",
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
                "action": {
                  "type": "string",
                  "enum": [
                    "create_table", "set_table_cell", "add_table_row", "delete_table_row",
                    "add_table_column", "delete_table_column",
                    "create_chart", "read_chart", "update_chart_data"
                  ]
                },
                "target_id": { "type": "string" },
                "name": { "type": "string" },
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
                "headers": { "type": "array", "items": { "type": "string" } },
                "rows": { "type": "array", "items": { "type": "array", "items": { "type": "string" } } },
                "header_fill_hex": { "type": "string" },
                "row_index": { "type": "integer", "minimum": 1 },
                "column_index": { "type": "integer", "minimum": 1 },
                "cell_text": { "type": "string" },
                "row_values": { "type": "array", "items": { "type": "string" } },
                "column_values": { "type": "array", "items": { "type": "string" } },
                "chart_type": { "type": "string", "enum": ["column", "bar", "line", "pie"] },
                "chart_title": { "type": "string" },
                "categories": { "type": "array", "items": { "type": "string" } },
                "series": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "name": { "type": "string" },
                      "values": { "type": "array", "items": { "type": "number" } },
                      "color_hex": { "type": "string" }
                    },
                    "required": ["name", "values"],
                    "additionalProperties": false
                  }
                },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "slide_number", "action"],
              "additionalProperties": false
            }
          }
        ]
        """;

        var items = JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP PPT deep tool definitions.");
        foreach (var item in items)
        {
            target.Add(item!.DeepClone());
        }
    }
}
