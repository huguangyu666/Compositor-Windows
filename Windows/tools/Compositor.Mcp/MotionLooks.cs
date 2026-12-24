using System.Text.Json.Nodes;

namespace Compositor.Mcp;

public static partial class Program
{
    private static JsonObject MotionLooksTool() => new()
    {
        ["name"] = "list_motion_looks",
        ["description"] = "Search bundled motion references by id, title or tags. Optional JPEG strips show four phases. Returns source paths for trusted local Python rendering, never executes them.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["query"] = new JsonObject { ["type"]="string" },
                ["previews"] = new JsonObject { ["type"]="boolean", ["default"]=false }
            }
        },
        ["annotations"] = new JsonObject { ["readOnlyHint"]=true, ["openWorldHint"]=false }
    };

    private static JsonObject ListMotionLooks(JsonObject args)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "looks");
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "catalog.json")))!.AsArray();
        var terms = (args["query"]?.GetValue<string>() ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = new JsonArray();
        foreach (var row in rows.OfType<JsonObject>())
        {
            string tags = string.Join(" ", row["tags"]!.AsArray().Select(tag => tag!.GetValue<string>()));
            string index = $"{row["id"]} {row["title"]} {tags}";
            if (!terms.All(term => index.Contains(term, StringComparison.OrdinalIgnoreCase))) continue;
            var item = row.DeepClone().AsObject();
            foreach (string field in new[] { "source", "preview" })
            {
                string file = item[field]!.GetValue<string>();
                if (Path.GetFileName(file) != file || !File.Exists(Path.Combine(root, file)))
                    throw new InvalidDataException($"Invalid catalog file {file}.");
                item[field] = Path.Combine(root, file);
            }
            matches.Add(item);
        }
        var payload = new JsonObject { ["looks"] = matches };
        var result = TextResult(payload.ToJsonString());
        result["structuredContent"] = payload;
        if (args["previews"]?.GetValue<bool>() == true)
            foreach (var item in matches)
                result["content"]!.AsArray().Add(new JsonObject
                {
                    ["type"]="image", ["mimeType"]="image/jpeg",
                    ["data"]=Convert.ToBase64String(File.ReadAllBytes(item!["preview"]!.GetValue<string>()))
                });
        return result;
    }
}
