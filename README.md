# PromptWholesaler

ComfyUI-PromptRetailer が使う抽選定義を Windows 上で編集・配置する WPF アプリです。.NET 10 Windows Desktop Runtime が必要です。
画面のライト／ダーク表示は Windows のアプリモード設定に追従します。

1. Visual Studio で `PromptWholesaler.slnx` を開いて起動するか、リポジトリ直下で `dotnet run --project PromptWholesaler` を実行します。
2. 起動時のサンプルから始めるか、用意した編集プロジェクトまたは実行定義 JSON を開きます。候補は **候補・AI 提案**、カテゴリや意味属性は **定義 JSON** で編集できます。
3. AI で候補を増やす場合は、対象カテゴリを選んで依頼文をコピーします。AI の回答を貼り付けて解析し、採用する候補と新規属性を選んでマージします。
4. Retailer の実際のインストールフォルダーを選び、**定義を配置**を押します。編集プロジェクトの保存とは別操作です。配置した定義は次に実行を始めるジョブで使われます。
5. **収集語彙**から受信語彙を読み込み、AI へ渡さない語彙を選択できます。除外リストは編集プロジェクトに保存します。

[基本設計書](spec/PromptRetailer_PromptWholesaler_Design_0.1.0.md) に連携契約、継続動作、初期対応範囲を記載しています。実行用スキーマとサンプルは Retailer の `contract/` を正本として、アプリの `Contract/` に同じ版を同梱します。
