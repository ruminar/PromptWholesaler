using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PromptWholesaler;

public partial class MainWindow : Window
{
    private sealed record Item(string Id, string Label, JsonObject Data);
    private sealed record ProposalItem(string Category, string Id, string Label, JsonObject? Candidate, string? Description)
    {
        public string Details => Candidate is null ? Description ?? "" : DefinitionContract.Document(Candidate);
    }

    private readonly ObservableCollection<ProposalItem> _proposals = [];
    private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
    private string[] _observed = [];
    private bool _refreshing;
    private bool _dirty;

    public MainWindow()
    {
        InitializeComponent();
        Proposals.ItemsSource = _proposals;
        SetDefinition(DefinitionContract.Example());
        DefinitionEditor.TextChanged += (_, _) => _dirty = true;
        Closing += ConfirmClosing;
        Report("サンプルを開きました。候補の編集や AI 依頼文の作成を始められます。");
    }

    private void Report(string message, bool error = false)
    {
        Status.Text = message;
        if (error)
            Status.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        else
            Status.ClearValue(TextBlock.ForegroundProperty);
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException or ExternalException)
        {
            Report(error.Message, error: true);
        }
    }

    private bool ConfirmDiscard() => !_dirty || MessageBox.Show(this, "保存していない編集があります。このまま続けますか？",
        Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void ConfirmClosing(object? sender, CancelEventArgs args) => args.Cancel = !ConfirmDiscard();

    private JsonObject ReadDefinition(bool requireProviders = false)
    {
        var definition = DefinitionContract.ParseObject(DefinitionEditor.Text);
        DefinitionContract.ValidateDefinition(definition, requireProviders);
        return definition;
    }

    private string SelectedCategory() => (CategoryPicker.SelectedItem as Item)?.Id
        ?? throw new InvalidOperationException("対象カテゴリを選択してください。");

    private static JsonObject Category(JsonObject definition, string id) =>
        DefinitionContract.Objects(definition["categories"]).FirstOrDefault(item => DefinitionContract.Text(item, "id") == id)
        ?? throw new InvalidOperationException($"カテゴリ {id} が定義にありません。");

    private void SetDefinition(JsonObject definition, string? selectCandidate = null)
    {
        string? categoryId = (CategoryPicker.SelectedItem as Item)?.Id;
        var categories = DefinitionContract.Objects(definition["categories"]).Select(item =>
        {
            string id = DefinitionContract.Text(item, "id");
            string name = item["name"]?.GetValue<string>() ?? id;
            return new Item(id, name == id ? id : $"{name}  ({id})", item);
        }).ToArray();
        _refreshing = true;
        try
        {
            DefinitionEditor.Text = DefinitionContract.Document(definition);
            CategoryPicker.ItemsSource = categories;
            CategoryPicker.SelectedItem = categories.FirstOrDefault(item => item.Id == categoryId) ?? categories.FirstOrDefault();
            ProfileLabel.Text = DefinitionContract.Text(definition, "profile_id");
        }
        finally
        {
            _refreshing = false;
        }
        ShowCandidates(selectCandidate);
    }

    private void ShowCandidates(string? select = null)
    {
        var category = (Item?)CategoryPicker.SelectedItem;
        var candidates = DefinitionContract.Objects(category?.Data["candidates"])
            .Select(item => new Item(DefinitionContract.Text(item, "id"),
                $"{DefinitionContract.Text(item, "prompt")}  [{DefinitionContract.Text(item, "id")}]", item)).ToArray();
        ExistingCandidates.ItemsSource = candidates;
        ExistingCandidates.SelectedItem = candidates.FirstOrDefault(item => item.Id == select) ?? candidates.FirstOrDefault();
        if (candidates.Length == 0)
            CandidateEditor.Clear();
    }

    private void CategoryChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_refreshing)
            ShowCandidates();
    }

    private void CandidateChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ExistingCandidates.SelectedItem is Item candidate)
            CandidateEditor.Text = DefinitionContract.Document(candidate.Data);
    }

    private void LoadExample(object sender, RoutedEventArgs args) => Run(() =>
    {
        if (!ConfirmDiscard()) return;
        SetDefinition(DefinitionContract.Example());
        _excluded.Clear();
        _proposals.Clear();
        ProposalInput.Clear();
        RefreshVocabulary();
        _dirty = false;
        Report("サンプルを開きました。");
    });

    private void OpenProject(object sender, RoutedEventArgs args) => Run(() =>
    {
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog { Filter = "プロジェクト・実行定義 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var (definition, excluded) = ProjectFiles.LoadProject(dialog.FileName);
        SetDefinition(definition);
        _excluded.Clear();
        _excluded.UnionWith(excluded);
        _proposals.Clear();
        ProposalInput.Clear();
        RefreshVocabulary();
        _dirty = false;
        Report($"開きました　{dialog.FileName}");
    });

    private void SaveProject(object sender, RoutedEventArgs args) => Run(() =>
    {
        var definition = ReadDefinition();
        var dialog = new SaveFileDialog
        {
            Filter = "編集プロジェクト (*.json)|*.json",
            FileName = $"{DefinitionContract.Text(definition, "profile_id")}.project.json",
            DefaultExt = ".json",
        };
        if (dialog.ShowDialog(this) != true) return;
        string folder = RetailerFolder.Text;
        if (folder.Length > 0 && string.Equals(Path.GetFullPath(Path.Combine(folder, "data", "definitions")),
                Path.GetDirectoryName(dialog.FileName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("編集プロジェクトは Retailer の definitions フォルダー外に保存してください。");
        ProjectFiles.SaveProject(dialog.FileName, definition, _excluded);
        SetDefinition(definition);
        _dirty = false;
        Report($"編集プロジェクトを保存しました　{dialog.FileName}");
    });

    private void ApplyDefinition(object sender, RoutedEventArgs args) => Run(() =>
    {
        SetDefinition(ReadDefinition());
        Report("定義 JSON を編集画面に反映しました。");
    });

    private void ValidateDefinition(object sender, RoutedEventArgs args) => Run(() =>
    {
        var definition = ReadDefinition(requireProviders: true);
        SetDefinition(definition);
        string[] empty = DefinitionContract.Objects(definition["categories"])
            .Where(category => DefinitionContract.Text(category, "selection") == "required"
                && !DefinitionContract.Objects(category["candidates"]).Any(candidate => candidate["enabled"]?.GetValue<bool>() != false))
            .Select(category => DefinitionContract.Text(category, "id")).ToArray();
        Report(empty.Length == 0 ? "定義の構造と参照を検証しました。"
            : $"構造と参照は有効です。次の必須カテゴリには抽選候補がありません　{string.Join(", ", empty)}");
    });

    private void SelectRetailerFolder(object sender, RoutedEventArgs args) => Run(() =>
    {
        var dialog = new OpenFolderDialog { Title = "ComfyUI-PromptRetailer のフォルダーを選択" };
        if (dialog.ShowDialog(this) != true) return;
        RetailerFolder.Text = dialog.FolderName;
        _observed = [];
        RefreshVocabulary();
    });

    private string Destination() => RetailerFolder.Text.Length > 0 ? RetailerFolder.Text
        : throw new InvalidOperationException("Retailer フォルダーを選択してください。");

    private void DeployDefinition(object sender, RoutedEventArgs args) => Run(() =>
    {
        string path = ProjectFiles.Deploy(Destination(), ReadDefinition(requireProviders: true));
        Report($"定義を配置しました　{path}");
    });

    private void AddCandidate(object sender, RoutedEventArgs args) => EditCandidate(update: false);
    private void UpdateCandidate(object sender, RoutedEventArgs args) => EditCandidate(update: true);

    private void EditCandidate(bool update) => Run(() =>
    {
        var definition = ReadDefinition();
        var category = Category(definition, SelectedCategory());
        var candidates = category["candidates"]!.AsArray();
        var value = DefinitionContract.ParseObject(CandidateEditor.Text);
        DefinitionContract.ValidateCandidate(value);
        string id = DefinitionContract.Text(value, "id");
        if (update)
        {
            int index = SelectedIndex(candidates);
            if (DefinitionContract.Text(candidates[index]!.AsObject(), "id") != id)
                throw new InvalidOperationException("候補 ID は固定です。新しい ID の候補は追加してください。");
            candidates[index] = value;
        }
        else
        {
            candidates.Add(value);
        }
        DefinitionContract.ValidateDefinition(definition, requireProviders: false);
        SetDefinition(definition, id);
        Report(update ? "選択候補を更新しました。" : "候補を追加しました。");
    });

    private int SelectedIndex(JsonArray candidates)
    {
        if (ExistingCandidates.SelectedItem is Item row)
            for (int index = 0; index < candidates.Count; index++)
                if (DefinitionContract.Text(candidates[index]!.AsObject(), "id") == row.Id)
                    return index;
        throw new InvalidOperationException("既存候補を選択してください。");
    }

    private void RemoveCandidate(object sender, RoutedEventArgs args) => Run(() =>
    {
        var definition = ReadDefinition();
        var candidates = Category(definition, SelectedCategory())["candidates"]!.AsArray();
        candidates.RemoveAt(SelectedIndex(candidates));
        DefinitionContract.ValidateDefinition(definition, requireProviders: false);
        SetDefinition(definition);
        Report("選択候補を削除しました。");
    });

    private void ComposeRequest(object sender, RoutedEventArgs args) => Run(() =>
    {
        var definition = ReadDefinition();
        var request = new RequestWindow(definition, SelectedCategory(),
            _observed.Where(term => !_excluded.Contains(term)).ToArray()) { Owner = this };
        request.ShowDialog();
    });

    private void ParseProposal(object sender, RoutedEventArgs args) => Run(() =>
    {
        string text = ProposalInput.Text.Trim();
        int opening = text.IndexOf('\n');
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal)
            && opening >= 0 && opening < text.Length - 3)
            text = text[(opening + 1)..^3].Trim();

        var answer = DefinitionContract.ValidateProposal(text);
        var definition = ReadDefinition();
        string category = DefinitionContract.Text(answer, "category_id");
        if (category != SelectedCategory())
            throw new InvalidOperationException($"AI 回答の対象カテゴリ {category} を選択してから取り込んでください。");
        var current = Category(definition, category);
        var candidateIds = DefinitionContract.Objects(current["candidates"])
            .Select(candidate => DefinitionContract.Text(candidate, "id")).ToHashSet(StringComparer.Ordinal);
        var existingKeys = DefinitionContract.Objects(definition["categories"])
            .SelectMany(item => DefinitionContract.Objects(item["candidates"]))
            .Select(candidate => DefinitionContract.Key(DefinitionContract.Text(candidate, "prompt")))
            .Concat(DefinitionContract.Objects(definition["external_bindings"])
                .Select(binding => DefinitionContract.Key(DefinitionContract.Text(binding, "match"))))
            .ToHashSet(StringComparer.Ordinal);
        var rows = new List<ProposalItem>();
        foreach (var item in DefinitionContract.Objects(answer["new_candidates"]))
        {
            string id = DefinitionContract.Text(item, "id");
            string prompt = DefinitionContract.Text(item, "prompt");
            string review = candidateIds.Contains(id) || existingKeys.Contains(DefinitionContract.Key(prompt)) ? "  [重複を確認]" : "";
            rows.Add(new ProposalItem(category, id, $"{prompt}  [{id}]{review}", item, null));
        }
        foreach (var item in answer["new_semantic_tags"]!.AsObject())
            rows.Add(new ProposalItem(category, item.Key, $"属性  {item.Key}  {item.Value!.GetValue<string>()}",
                null, item.Value!.GetValue<string>()));

        _proposals.Clear();
        foreach (var row in rows)
            _proposals.Add(row);
        Report($"{rows.Count} 件の提案を読み込みました。採用する行を選択してください。");
    });

    private void SelectAllCandidates(object sender, RoutedEventArgs args)
    {
        Proposals.UnselectAll();
        foreach (var row in _proposals.Where(row => row.Candidate is not null))
            Proposals.SelectedItems.Add(row);
    }

    private void DiscardProposals(object sender, RoutedEventArgs args)
    {
        foreach (var row in Proposals.SelectedItems.Cast<ProposalItem>().ToArray())
            _proposals.Remove(row);
    }

    private void MergeProposals(object sender, RoutedEventArgs args) => Run(() =>
    {
        var selected = Proposals.SelectedItems.Cast<ProposalItem>().ToArray();
        if (selected.Length == 0)
            throw new InvalidOperationException("マージする提案を選択してください。");

        var definition = ReadDefinition();
        string category = SelectedCategory();
        if (selected.Any(row => row.Category != category))
            throw new InvalidOperationException("提案の対象カテゴリを選択してください。");
        var candidates = Category(definition, category)["candidates"]!.AsArray();
        var tags = definition["semantic_tags"]!.AsObject();
        foreach (var row in selected)
        {
            if (row.Candidate is not null)
                candidates.Add(row.Candidate.DeepClone());
            else if (!tags.ContainsKey(row.Id))
                tags.Add(row.Id, JsonValue.Create(row.Description));
            else if (tags[row.Id]!.GetValue<string>() != row.Description)
                throw new InvalidOperationException($"既存属性 {row.Id} の説明は上書きできません。");
        }

        DefinitionContract.ValidateDefinition(definition, requireProviders: false);
        SetDefinition(definition, selected.LastOrDefault(row => row.Candidate is not null)?.Id);
        foreach (var row in selected)
            _proposals.Remove(row);

        try
        {
            DefinitionContract.ValidateDefinition(definition);
            Report($"{selected.Length} 件をマージしました。");
        }
        catch (InvalidDataException error)
        {
            Report($"マージしました。配置前に解決してください。{error.Message}", error: true);
        }
    });

    private void LoadVocabulary(object sender, RoutedEventArgs args) => Run(() =>
    {
        _observed = ProjectFiles.ReadVocabulary(Destination());
        RefreshVocabulary();
        Report($"{_observed.Length} 件の収集語彙を読み込みました。");
    });

    private void RefreshVocabulary()
    {
        ObservedVocabulary.ItemsSource = _observed.Where(term => !_excluded.Contains(term)).ToArray();
        ExcludedVocabulary.ItemsSource = _excluded.Order(StringComparer.Ordinal).ToArray();
    }

    private void ExcludeVocabulary(object sender, RoutedEventArgs args)
    {
        _excluded.UnionWith(ObservedVocabulary.SelectedItems.Cast<string>());
        _dirty = true;
        RefreshVocabulary();
    }

    private void IncludeVocabulary(object sender, RoutedEventArgs args)
    {
        _excluded.ExceptWith(ExcludedVocabulary.SelectedItems.Cast<string>());
        _dirty = true;
        RefreshVocabulary();
    }
}
