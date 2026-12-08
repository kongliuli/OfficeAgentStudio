using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio.Host.GitEngine;

public sealed record JsonPatchOp(string Op, string Path, JsonNode? Value = null);

public static class JsonDeltaEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static List<JsonPatchOp> ComputeDiff(JsonNode? before, JsonNode? after)
    {
        var ops = new List<JsonPatchOp>();
        DiffNodes(before, after, string.Empty, ops);
        return ops;
    }

    public static JsonNode ApplyPatch(JsonNode baseDoc, IReadOnlyList<JsonPatchOp> ops)
    {
        var root = baseDoc.DeepClone();
        foreach (var op in ops)
        {
            if (string.IsNullOrEmpty(op.Path))
            {
                root = op.Value?.DeepClone() ?? new JsonObject();
                continue;
            }

            var segments = ParsePointer(op.Path);
            var parent = NavigateToParent(root, segments);
            var leafKey = segments[^1];

            if (parent is not JsonObject parentObj)
            {
                throw new InvalidOperationException($"Patch target parent at '{op.Path}' is not a JSON object.");
            }

            switch (op.Op)
            {
                case "add":
                case "replace":
                    parentObj[leafKey] = op.Value?.DeepClone();
                    break;
                case "remove":
                    parentObj.Remove(leafKey);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported patch op '{op.Op}'.");
            }
        }

        return root;
    }

    public static byte[] CompressUtf8(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(utf8, 0, utf8.Length);
        }
        return output.ToArray();
    }

    public static string DecompressUtf8(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static string SerializePatch(IReadOnlyList<JsonPatchOp> ops) =>
        JsonSerializer.Serialize(ops, JsonOptions);

    public static List<JsonPatchOp> DeserializePatch(string json) =>
        JsonSerializer.Deserialize<List<JsonPatchOp>>(json, JsonOptions) ?? [];

    public static string ComputeCanonicalSha256(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            WriteCanonicalJson(writer, node);
        }
        return Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
    }

    private static void WriteCanonicalJson(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var kv in obj.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(kv.Key);
                    WriteCanonicalJson(writer, kv.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr)
                {
                    WriteCanonicalJson(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    private static void DiffNodes(JsonNode? before, JsonNode? after, string path, List<JsonPatchOp> ops)
    {
        if (JsonNode.DeepEquals(before, after)) return;

        if (before is JsonObject beforeObj && after is JsonObject afterObj)
        {
            foreach (var kv in beforeObj)
            {
                var childPath = AppendPointer(path, kv.Key);
                if (!afterObj.ContainsKey(kv.Key))
                {
                    ops.Add(new JsonPatchOp("remove", childPath));
                }
                else
                {
                    DiffNodes(kv.Value, afterObj[kv.Key], childPath, ops);
                }
            }

            foreach (var kv in afterObj)
            {
                if (!beforeObj.ContainsKey(kv.Key))
                {
                    ops.Add(new JsonPatchOp("add", AppendPointer(path, kv.Key), kv.Value?.DeepClone()));
                }
            }

            return;
        }

        ops.Add(new JsonPatchOp("replace", path, after?.DeepClone()));
    }

    private static string AppendPointer(string basePath, string key)
    {
        var escaped = key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
        return $"{basePath}/{escaped}";
    }

    private static string[] ParsePointer(string path)
    {
        var raw = path.StartsWith('/') ? path[1..].Split('/') : path.Split('/');
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = raw[i].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
        }
        return raw;
    }

    private static JsonNode NavigateToParent(JsonNode root, string[] segments)
    {
        var current = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (current is not JsonObject obj || !obj.TryGetPropertyValue(segments[i], out var next) || next is null)
            {
                throw new InvalidOperationException($"Missing intermediate JSON path segment '{segments[i]}'.");
            }
            current = next;
        }
        return current;
    }
}
