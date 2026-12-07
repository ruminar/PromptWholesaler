using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PromptWholesaler;

internal static class DefinitionContract
{
    internal const int MaxJsonBytes = 16 * 1024 * 1024;
    private static readonly JsonObject Schema = ReadResource("definition.schema.json");
    private static readonly Regex Whitespace = new(@"[\u0009-\u000d\u0020\u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]+");
    private static readonly Regex Strength = new(@"\A\(([^,:()]+): *[+-]?[0-9]+(?:\.[0-9]+)? *\)\z");
    private static readonly Regex Reserved = new(@"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z");
    internal static readonly JsonSerializerOptions DisplayJson = new(JsonSerializerOptions.Default)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static string Document(JsonNode node) => node.ToJsonString(DisplayJson);
    internal static JsonObject Example() => ReadResource("anima_example.json");

    private static JsonObject ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"PromptWholesaler.Contract.{name}")
            ?? throw new InvalidOperationException($"Missing embedded contract {name}");
        using var reader = new StreamReader(stream);
        return ParseObject(reader.ReadToEnd());
    }

    internal static JsonObject ParseObject(string text) =>
        Parse(text) as JsonObject ?? throw new InvalidDataException("JSON オブジェクトを入力してください。");

    internal static JsonNode? Parse(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxJsonBytes)
            throw new InvalidDataException("JSON が 16 MiB を超えています。");
        using var document = JsonDocument.Parse(text);
        RejectDuplicates(document.RootElement, "$");
        return JsonNode.Parse(text);
    }

    private static void RejectDuplicates(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name))
                    throw new InvalidDataException($"{path}.{property.Name} が重複しています。");
                RejectDuplicates(property.Value, $"{path}.{property.Name}");
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                RejectDuplicates(item, path);
        }
        else if (element.ValueKind == JsonValueKind.String)
        {
            // Reading the value rejects invalid escaped Unicode before the document can be deployed.
            _ = element.GetString();
        }
    }

    internal static string[] Normalize(string prompt) => prompt.Split(',')
        .Select(part =>
        {
            string value = Whitespace.Replace(part, " ").Trim(' ');
            var match = Strength.Match(value);
            return match.Success && match.Groups[1].Value.Trim(' ').Length > 0
                ? match.Groups[1].Value.Trim(' ')
                : value;
        })
        .Where(part => part.Length > 0)
        .ToArray();

    internal static string Key(string prompt) => string.Join(",", Normalize(prompt));
    internal static string Text(JsonObject value, string property) => value[property]!.GetValue<string>();
    internal static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];
    internal static IEnumerable<string> Strings(JsonNode? node) =>
        node is JsonArray array ? array.Select(value => value!.GetValue<string>()) : [];

    private static void Check(bool passes, string path, string detail)
    {
        if (!passes)
            throw new InvalidDataException($"{path}　{detail}");
    }

    private static void Validate(JsonNode? value, JsonObject rules, string path)
    {
        if (rules["$ref"] is JsonValue reference)
            rules = Schema["$defs"]![reference.GetValue<string>().Split('/')[^1]]!.AsObject();

        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        string type = Text(rules, "type");
        bool numeric = type is "integer" or "number";
        double number = 0;
        bool valid = type switch
        {
            "object" => kind == JsonValueKind.Object,
            "array" => kind == JsonValueKind.Array,
            "string" => kind == JsonValueKind.String,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "integer" or "number" => kind == JsonValueKind.Number
                && double.TryParse(value!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && double.IsFinite(number) && (type != "integer" || double.IsInteger(number)),
            _ => throw new InvalidOperationException($"Unsupported schema type: {type}")
        };
        Check(valid, path, $"型は {type} を指定してください。");
        if (rules["const"] is JsonValue constant)
            Check(numeric && number == constant.GetValue<int>(), path, "未対応のバージョンです。");
        if (rules["enum"] is JsonArray allowed)
            Check(Strings(allowed).Contains(value!.GetValue<string>(), StringComparer.Ordinal), path, "未対応の値です。");

        switch (value)
        {
            case JsonObject map:
                CheckCount(map.Count, rules, path, "Properties");
                foreach (string required in Strings(rules["required"]))
                    Check(map.ContainsKey(required), $"{path}.{required}", "必須項目です。");
                foreach (var property in map)
                {
                    string propertyPath = $"{path}.{property.Key}";
                    if (rules["propertyNames"] is JsonObject keySchema)
                        Validate(JsonValue.Create(property.Key), keySchema, propertyPath);
                    var propertyRule = rules["properties"]?[property.Key] ?? rules["additionalProperties"];
                    if (propertyRule is JsonObject propertySchema)
                        Validate(property.Value, propertySchema, propertyPath);
                    else
                        Check(propertyRule?.GetValue<bool>() != false, propertyPath, "未定義の項目です。");
                }
                break;
            case JsonArray array:
                CheckCount(array.Count, rules, path, "Items");
                for (int index = 0; index < array.Count; index++)
                    Validate(array[index], rules["items"]!.AsObject(), $"{path}[{index}]");
                if (rules["uniqueItems"]?.GetValue<bool>() == true)
                    Check(Strings(array).Distinct(StringComparer.Ordinal).Count() == array.Count, path, "値が重複しています。");
                break;
            case JsonValue scalar when kind == JsonValueKind.String:
                string text = scalar.GetValue<string>();
                CheckCount(text.EnumerateRunes().Count(), rules, path, "Length");
                if (rules["pattern"] is JsonValue pattern)
                    Check(Regex.IsMatch(text, $"\\A(?:{pattern.GetValue<string>()})\\z"), path, "形式が正しくありません。");
                break;
            default:
                if (rules["exclusiveMinimum"] is JsonValue minimum)
                    Check(number > minimum.GetValue<int>(), path, "正の有限数を指定してください。");
                break;
        }
    }

    private static void CheckCount(int count, JsonObject rules, string path, string suffix) =>
        Check(count >= (rules[$"min{suffix}"]?.GetValue<int>() ?? 0)
           && count <= (rules[$"max{suffix}"]?.GetValue<int>() ?? int.MaxValue), path, "長さまたは件数が範囲外です。");

    internal static JsonObject ValidateProposal(string text)
    {
        var proposal = ParseObject(text);
        Validate(proposal, Schema["$defs"]!["proposal"]!.AsObject(), "$");
        return proposal;
    }

    internal static void ValidateCandidate(JsonObject candidate) =>
        Validate(candidate, Schema["$defs"]!["candidate"]!.AsObject(), "$");

    internal static void ValidateDefinition(JsonObject definition, bool requireProviders = true)
    {
        Validate(definition, Schema, "$");
        Check(!Reserved.IsMatch(Text(definition, "profile_id")), "profile_id", "予約名は使えません。");
        Check(DateTimeOffset.TryParseExact(Text(definition, "updated_at"),
            ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _), "updated_at", "UTC の日時が不正です。");

        var categories = Objects(definition["categories"]).ToList();
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var allKeys = new HashSet<string>(StringComparer.Ordinal);
        var providers = new HashSet<string>(StringComparer.Ordinal);
        var requirements = new List<(string Label, string Tag)>();
        var tags = definition["semantic_tags"]!.AsObject();
        for (int index = 0; index < categories.Count; index++)
        {
            string name = Text(categories[index], "id");
            Check(order.TryAdd(name, index), name, "カテゴリ ID が重複しています。");
            known.Add(name, new HashSet<string>(StringComparer.Ordinal));
        }

        foreach (var category in categories)
        {
            string name = Text(category, "id");
            var renderKeys = Strings(category["render_keys"]).ToHashSet(StringComparer.Ordinal);
            foreach (var candidate in Objects(category["candidates"]))
            {
                string id = Text(candidate, "id");
                string label = $"{name}.{id}";
                string key = Key(Text(candidate, "prompt"));
                Check(known[name].Add(id), label, "候補 ID が重複しています。");
                Check(key.Length > 0 && allKeys.Add(key), label, "空または重複の照合キーです。");

                var provide = Strings(candidate["provide"]).ToArray();
                var require = Strings(candidate["require"]).ToArray();
                var forbid = Strings(candidate["forbid"]).ToArray();
                Check(provide.Concat(require).Concat(forbid).All(tags.ContainsKey), label, "未登録の意味属性があります。");
                Check(!require.Intersect(forbid, StringComparer.Ordinal).Any()
                    && !provide.Intersect(forbid, StringComparer.Ordinal).Any(), label, "同じ意味属性の条件が矛盾します。");
                providers.UnionWith(provide);
                requirements.AddRange(require.Select(tag => (label, tag)));

                foreach (string target in Strings(candidate["generate"]))
                    Check(order.TryGetValue(target, out int index) && index > order[name]
                        && Text(categories[index], "selection") == "on_demand", label,
                        "generate には後続の on_demand カテゴリを指定してください。");

                var values = candidate["render_values"]?.AsObject() ?? new JsonObject();
                Check(renderKeys.SetEquals(values.Select(pair => pair.Key))
                    && values.All(pair => Key(pair.Value!.GetValue<string>()).Length > 0), label,
                    "render_values には宣言した整形キーと空でない値が必要です。");
                if (candidate["render"] is JsonObject render)
                {
                    string source = Text(render, "from_category");
                    string template = Text(render, "template");
                    int placeholder = template.IndexOf("{value}", StringComparison.Ordinal);
                    string literal = template.Replace("{value}", "", StringComparison.Ordinal);
                    Check(source != name && order.TryGetValue(source, out int index)
                        && Strings(categories[index]["render_keys"]).Contains(Text(render, "value_key"), StringComparer.Ordinal)
                        && placeholder >= 0 && placeholder == template.LastIndexOf("{value}", StringComparison.Ordinal)
                        && !literal.Contains('{') && !literal.Contains('}'), label, "整形の参照またはテンプレートが不正です。");
                }
            }
        }

        if (requireProviders)
            foreach (var (label, tag) in requirements)
                Check(providers.Contains(tag), label, $"{tag} を提供する候補がありません。");

        foreach (var binding in Objects(definition["external_bindings"]))
        {
            var select = binding["select"]!.AsObject();
            string alias = Key(Text(binding, "match"));
            Check(alias.Length > 0 && allKeys.Add(alias), "external_bindings", "空または重複の照合キーです。");
            Check(select.ContainsKey(Text(binding, "covers")) && select.All(pair =>
                known.TryGetValue(pair.Key, out var ids) && ids.Contains(pair.Value!.GetValue<string>())),
                "external_bindings", "外部対応が存在しない候補を参照しています。");
        }
    }
}
