using System.Text.Json.Nodes;

namespace Studio.Host.Mcp;

public static partial class McpToolRegistry
{
    static partial void AppendPdfDeepTools(JsonArray target)
    {
        const string json = """
        [
          {
            "name": "pdf_export_baked",
            "title": "Export Baked PDF with Overlays",
            "description": "Physically bake page order, highlights, underlines, sticky note badges, and matching AcroForm field values into a standalone {document_id}.baked.pdf file.",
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
                "document_id": { "type": "string", "minLength": 1 }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_manage_pages",
            "title": "Manage PDF Pages (Merge, Split, Rotate, Watermark, Redact)",
            "description": "Execute physical PDF operations via PDFsharp: merge multiple PDFs, split by page ranges (e.g. '1-2,3'), rotate pages, stamp diagonal watermark (supports CJK), or apply opaque redaction masks. Action 'redact' or overwrite=true triggers SEP-2322 human approval.",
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
                "action": { "type": "string", "enum": ["merge", "split", "rotate", "watermark", "redact"] },
                "source_document_ids": {
                  "type": "array",
                  "items": { "type": "string", "minLength": 1 },
                  "description": "Document IDs to merge (in order) when action is 'merge'."
                },
                "pages": {
                  "type": "array",
                  "items": { "type": "integer", "minimum": 1 },
                  "description": "1-based page numbers for rotate; omit to rotate all pages."
                },
                "split_ranges": { "type": "string", "description": "Comma-separated ranges like '1-2,3,4-5' for split; omit to split every page." },
                "rotate_degrees": { "type": "integer", "default": 90 },
                "watermark_text": { "type": "string", "maxLength": 120 },
                "watermark_opacity": { "type": "number", "minimum": 0.03, "maximum": 0.9, "default": 0.2 },
                "redact_regions": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "page_number": { "type": "integer", "minimum": 1 },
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
                      "label": { "type": "string", "maxLength": 40 }
                    },
                    "required": ["page_number", "bbox"],
                    "additionalProperties": false
                  }
                },
                "output_document_id": { "type": "string", "minLength": 1 },
                "overwrite": { "type": "boolean", "default": false },
                "author": { "type": "string", "default": "agent:mcp" },
                "commit_message": { "type": "string", "maxLength": 200 }
              },
              "required": ["workspace_id", "branch_id", "document_id", "action"],
              "additionalProperties": false
            }
          },
          {
            "name": "pdf_inspect_forms",
            "title": "Inspect PDF AcroForm Fields",
            "description": "Inspect real interactive PDF AcroForm fields, returning field names, types, current values, options, 1-based page numbers, top-left normalized bounding boxes, and readonly flags.",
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
            "name": "pdf_render_page_image",
            "title": "Render PDF Page Image via Studio Canvas",
            "description": "Request a PNG base64 render of a PDF page (optionally cropped to a normalized bbox) from the attached Studio browser PDFium canvas. Gracefully returns status='canvas_unavailable' if no browser canvas is connected.",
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
                "page_number": { "type": "integer", "minimum": 1, "default": 1 },
                "scale": { "type": "number", "minimum": 0.5, "maximum": 3.0, "default": 1.5 },
                "crop_bbox": {
                  "type": "object",
                  "properties": {
                    "x0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y0": { "type": "number", "minimum": 0, "maximum": 1 },
                    "x1": { "type": "number", "minimum": 0, "maximum": 1 },
                    "y1": { "type": "number", "minimum": 0, "maximum": 1 }
                  },
                  "required": ["x0", "y0", "x1", "y1"],
                  "additionalProperties": false
                }
              },
              "required": ["workspace_id", "branch_id", "document_id"],
              "additionalProperties": false
            }
          }
        ]
        """;

        var items = JsonNode.Parse(json)?.AsArray()
            ?? throw new InvalidOperationException("Failed to parse MCP PDF deep tool definitions.");

        foreach (var node in items)
        {
            target.Add(node!.DeepClone());
        }
    }
}
