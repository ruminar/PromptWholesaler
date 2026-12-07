using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace PromptWholesaler;

internal static class ProjectFiles
{
    internal static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > DefinitionContract.MaxJsonBytes)
            throw new InvalidDataException("ファイルが 16 MiB を超えています。");
        using var reader = new StreamReader(stream, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    private static void Write(string path, string content)
    {
        var bytes = new UTF8Encoding(false, true).GetBytes(content + "\n");
        if (bytes.Length > DefinitionContract.MaxJsonBytes)
            throw new InvalidDataException("保存ファイルが 16 MiB を超えています。");
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".promptwholesaler-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, path, overwrite: true);
                    break;
                }
                catch (IOException error) when (attempt < 4 && (error.HResult & 0xffff) is 32 or 33)
                {
                    Thread.Sleep(25);
                }
            }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal static (JsonObject Definition, string[] Excluded) LoadProject(string path)
    {
        var file = DefinitionContract.ParseObject(Read(path));
        if (!file.ContainsKey("project_version"))
        {
            DefinitionContract.ValidateDefinition(file, requireProviders: false);
            return (file, []);
        }
        if (file["project_version"]?.GetValue<int>() != 1 || file["definition"] is not JsonObject definition
            || file["excluded_terms"] is not JsonArray excluded)
            throw new InvalidDataException("未対応の編集プロジェクト形式です。");
        DefinitionContract.ValidateDefinition(definition, requireProviders: false);
        return (definition, DefinitionContract.Strings(excluded).SelectMany(DefinitionContract.Normalize)
            .Distinct(StringComparer.Ordinal).ToArray());
    }

    internal static void SaveProject(string path, JsonObject definition, IEnumerable<string> excluded)
    {
        var project = new JsonObject
        {
            ["project_version"] = 1,
            ["definition"] = definition.DeepClone(),
            ["excluded_terms"] = new JsonArray(excluded.Order(StringComparer.Ordinal)
                .Select(term => (JsonNode?)JsonValue.Create(term)).ToArray()),
        };
        Write(path, DefinitionContract.Document(project));
    }

    internal static string Deploy(string retailerFolder, JsonObject definition)
    {
        if (!Directory.Exists(retailerFolder) || !File.Exists(Path.Combine(retailerFolder, "contract", "definition.schema.json"))
            || !File.Exists(Path.Combine(retailerFolder, "nodes.py")))
            throw new InvalidDataException("配置先に ComfyUI-PromptRetailer のインストールフォルダーを指定してください。");
        DefinitionContract.ValidateDefinition(definition);
        var published = (JsonObject)definition.DeepClone();
        published["updated_at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        string path = Path.Combine(retailerFolder, "data", "definitions", DefinitionContract.Text(published, "profile_id") + ".json");
        Write(path, DefinitionContract.Document(published));
        return path;
    }

    internal static string[] ReadVocabulary(string folder)
    {
        var path = Path.Combine(folder, "data", "observed_prompts.json");
        if (DefinitionContract.Parse(Read(path)) is not JsonArray terms)
            throw new InvalidDataException("収集語彙は JSON の文字列配列である必要があります。");
        return DefinitionContract.Strings(terms).SelectMany(DefinitionContract.Normalize)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}
