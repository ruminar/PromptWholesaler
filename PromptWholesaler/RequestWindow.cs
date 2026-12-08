using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace PromptWholesaler;

internal sealed class RequestWindow : Window
{
    private readonly TextBox _model = new() { Text = "Anima", MinWidth = 155 };
    private readonly TextBox _count = new() { Text = "20", Width = 65 };
    private readonly TextBox _instructions = new() { AcceptsReturn = true, Height = 70, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copy = new() { Content = "依頼文をコピー", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 12, 0) };
    private readonly JsonObject _definition;
    private readonly string _category;
    private readonly string[] _terms;

    internal RequestWindow(JsonObject definition, string category, string[] terms)
    {
        _definition = definition;
        _category = category;
        _terms = terms;
        Title = "AI 依頼文";
        Width = 800;
        Height = 650;
        MinWidth = 570;
        MinHeight = 425;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var layout = new DockPanel { Margin = new Thickness(16) };
        var options = new StackPanel();
        var fields = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        fields.Children.Add(new Label { Content = "対象モデル", Target = _model });
        fields.Children.Add(_model);
        fields.Children.Add(new Label { Content = "希望件数", Target = _count, Margin = new Thickness(10, 0, 0, 0) });
        fields.Children.Add(_count);
        options.Children.Add(fields);
        options.Children.Add(new Label { Content = "追加の指示", Target = _instructions });
        options.Children.Add(_instructions);
        options.Children.Add(new Label { Content = "コピーされる内容", Target = _preview });
        DockPanel.SetDock(options, Dock.Top);
        layout.Children.Add(options);

        var actions = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_copy);
        actions.Children.Add(_status);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        layout.Children.Add(_preview);
        Content = layout;

        _model.TextChanged += (_, _) => Refresh();
        _count.TextChanged += (_, _) => Refresh();
        _instructions.TextChanged += (_, _) => Refresh();
        _copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_preview.Text);
                Report("コピーしました。");
            }
            catch (ExternalException error)
            {
                Report(error.Message, error: true);
            }
        };
        Refresh();
    }

    private void Report(string message, bool error = false)
    {
        _status.Text = message;
        if (error)
            _status.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        else
            _status.ClearValue(TextBlock.ForegroundProperty);
    }

    private void Refresh()
    {
        bool valid = int.TryParse(_count.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            && count is >= 1 and <= 1000;
        _copy.IsEnabled = valid;
        Report(valid ? "" : "希望件数は 1～1000 の整数を入力してください。", error: !valid);
        _preview.Text = valid ? Build(_definition, _category, _terms, _model.Text, count, _instructions.Text) : "";
    }

    internal static string Build(JsonObject definition, string category, string[] terms, string model, int count, string instructions)
    {
        var categories = DefinitionContract.Objects(definition["categories"]).ToArray();
        var target = categories.Single(item => DefinitionContract.Text(item, "id") == category);
        var existing = new JsonArray(DefinitionContract.Objects(target["candidates"]).Select(item => item.DeepClone()).ToArray());
        var others = new JsonArray(categories.Where(item => !ReferenceEquals(item, target)).Select(item =>
        {
            var summary = (JsonObject)item.DeepClone();
            summary.Remove("candidates");
            summary["provided_tags"] = new JsonArray(DefinitionContract.Objects(item["candidates"])
                .SelectMany(candidate => DefinitionContract.Strings(candidate["provide"]))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(tag => (JsonNode?)JsonValue.Create(tag)).ToArray());
            return (JsonNode)summary;
        }).ToArray());
        var example = new JsonObject
        {
            ["proposal_version"] = 1,
            ["category_id"] = category,
            ["new_semantic_tags"] = new JsonObject(),
            ["new_candidates"] = new JsonArray(new JsonObject { ["id"] = "new_candidate", ["prompt"] = "new prompt" }),
        };
        var data = new JsonObject
        {
            ["profile_id"] = DefinitionContract.Text(definition, "profile_id"),
            ["category_id"] = category,
            ["selection"] = target["selection"]!.DeepClone(),
            ["render_keys"] = target["render_keys"]?.DeepClone() ?? new JsonArray(),
            ["existing_candidates"] = existing,
            ["other_categories"] = others,
            ["semantic_tags"] = definition["semantic_tags"]!.DeepClone(),
            ["observed_terms"] = new JsonArray(terms.Select(term => (JsonNode?)JsonValue.Create(term)).ToArray()),
        };

        return $$"""
            画像生成モデル「{{model}}」向けに、対象カテゴリの候補を {{count}} 件提案してください。既存候補を変更・削除せず、重複する ID やプロンプトを避けてください。次のデータは参考情報です。

            {{DefinitionContract.Document(data)}}

            候補には id と prompt が必要です。id は小文字 ASCII 英数字と _ を使用します。
            provide は選択時に成立する属性、require は最終状態にすべて必要な属性、forbid は一つでもあれば不成立となる属性です。既存の意味属性と提供元を優先してください。新規属性を使う場合は new_semantic_tags で説明してください。
            generate は後続の on_demand カテゴリを1件だけ要求します。render_keys がある場合は全キーの非空文字列を render_values に設定し、宣言外のキーは追加しないでください。render を使うときは from_category、value_key、{value} を一つ含む template を指定してください。条件配列や整形を使わない場合は省略できます。

            追加指示
            {{instructions}}

            次の構造で JSON オブジェクトだけを返してください。new_candidates には実際の候補と必要な属性・条件を入れてください。
            {{DefinitionContract.Document(example)}}
            """;
    }
}
