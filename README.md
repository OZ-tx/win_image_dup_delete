# Windows画像重複整理アプリ

## 概要

Windowsネイティブアプリとして、指定フォルダー内の画像ファイルを分析し、重複候補を利用者が確認して安全に整理する。完全一致検出に加え、CPUまたはCUDA対応NVIDIA GPUを使った類似画像候補の検出も任意で利用できる。SQLiteの分析結果DBを使い、内容が変わっていない画像のpHashを再利用する。

## 仕様

詳細な機能要件、操作フロー、安全性、性能・メモリ方針、データベース、検証方針、今後のロードマップは[仕様書](docs/specification.md)を参照してください。

## 開発ロードマップ

### Phase 0：基盤と設計（実装済み）

WinUI 3 / C# / MSIX、SQLite基盤、レイヤー分離、画像形式の選別、メモリ方針を整備。当初は.NET 10を採用し、現行のアプリは.NET 11をターゲットとする。Developer Mode有効化後のMSIX起動を確認済み。

### Phase 1：完全一致MVP（実装済み）

再帰スキャン、サイズ絞り込みとSHA-256、最大4並列処理、安全なファイル整理、サムネイル比較と選択UIを実装。自動テストを整備。詳細と確認状況は[仕様書](docs/specification.md)を参照。

### Phase 2：類似画像判定（オプション、実装済み）

DCT知覚ハッシュのCUDA/GPUおよびCPU計算、Hamming距離検索を実装。しきい値が100%未満の場合、pHash候補にCPUでエッジ構造検証を適用し、CPUモードではORB/Visual Vocabularyによるトリミング候補検索とSSIM詳細比較を個別に有効化できる。100%ではCPU pHashフォールバックとCPU詳細分析を省略し、CUDA利用時はpHash一致候補を表示する。100%かつCUDA無効・利用不可時は完全一致のみを扱う。詳細は[仕様書](docs/specification.md)を参照。

### Phase 3：DBキャッシュと再実行の高速化（基本機能実装済み）

保存済みデータの内容検証とpHash再利用、正常完了したスキャン範囲の古い記録整理、分析キャッシュ全消去、DBスキーマ移行を実装。オプションで分析DBのパス確認・キャッシュ全消去・自動バックアップ設定ができる。内容変更の見逃しを防ぐため、キャッシュ検証時はファイルを再読込してSHA-256を計算する。詳細は[仕様書](docs/specification.md)を参照。

### Phase 4：削除候補自動選択（実装済み）

「自動選択設定」で、残す画像の優先条件を解像度・ファイルサイズ・更新日時・フォルダー階層から1～4項目選び、それぞれ高い／低い、新しい／古いなどの方向と優先順位を指定できる。設定は次回起動時も保持する。スキャン後に自動選択を実行すると既存のマークを維持して候補を追加し、重複する完全一致・類似グループすべてに少なくとも1ファイルを残す。取得できない情報があるグループは見送って通知する。自動選択では削除・移動せず、利用者が結果を確認・変更してから実行する。詳しい優先順位は[仕様書](docs/specification.md)を参照。

### Phase 5：性能・メモリ制御（基本機能実装済み）

オプションで分析時のメモリ目標を設定できる。搭載メモリの1～80%（初期値10%）またはMiBで指定し、目標に応じて並列数・バッファ・バッチを調整する。スキャン／自動選択中はプロセスの専有コミット量とシステムの空き物理メモリを監視し、目標到達・空き不足時に処理を中止する。これは厳密な物理メモリ上限ではなく、瞬間的な超過は起こりうる。対象と制限、合成データの測定結果は[仕様書](docs/specification.md)を参照。

## テスト方針

テスト戦略、各テストの目的・確認内容、配置と実行方法は[テストガイド](docs/testing.md)を参照。仕様に対する検証方針は[仕様書](docs/specification.md#11-検証方針)に記載する。主な自動テストとビルドの実行方法は次の通り。

## 開発・検証

- `global.json`で指定された.NET 11.0.101 SDK（`latestFeature`ロールフォワード）とWindows App SDK対応のWindows開発環境が必要。アプリは.NET 11、Core・Infrastructure・テストは.NET 10をターゲットとするため、テスト実行には.NET 10ランタイムも必要。
- ソリューション全体のビルド：`dotnet build WinImageDupDelete.slnx`
- テストとカバレッジ収集：`dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --collect:"XPlat Code Coverage"`
- 実アプリのキャッシュ更新・自動選択UIテスト：`$env:WIN_IMAGE_DUP_RUN_UI_TESTS='1'; dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "FullyQualifiedName~CacheUiSmokeTests"`。Windowsの対話デスクトップとMSIX開発環境が必要で、実行前にアプリを閉じる。通常のテスト実行ではスキップし、実行後は`Remove-Item Env:\WIN_IMAGE_DUP_RUN_UI_TESTS`で環境変数を解除する。
- 完全一致とpHashキャッシュの合成データ測定：`$env:WIN_IMAGE_DUP_RUN_PERF_TESTS='1'; dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "FullyQualifiedName~ScanPerformanceTests" --logger "console;verbosity=detailed"`。一時領域に合成ファイル5,000件を作り、通常のテストではスキップする。実行後は`Remove-Item Env:\WIN_IMAGE_DUP_RUN_PERF_TESTS`で環境変数を解除する。
- 書式検証：`dotnet format WinImageDupDelete.slnx --verify-no-changes --no-restore`
- MSIXの生成・端末へのインストールには、開発者モードまたは信頼済み証明書による署名が必要。
- Visual StudioでのMSIXデバッグ設定と構成不整合の対処は[開発ガイド](docs/development.md)を参照。開発ガイドには.NET 10時点の記述が残るため、現行のターゲットは上記を参照する。

### GitHub Actions

- `.github/workflows/ci.yml`は`main`向けPull Requestの作成・更新・再オープン時に、Windows上のReleaseビルド、書式検証、CUDA実機テストを除くxUnitテスト、Coberturaカバレッジartifactの生成を行う。CodeQLと依存関係レビューもPR時に実行する。PRのないブランチへのpushや`main`へのpushでは、このCIワークフローは起動しない。
- `.github/workflows/publish.yml`は`main`へのpush時（通常はPRマージ後）にWindows x64向け単一EXEを発行し、Actions artifactとして保存するよう設定されている。
- **現行設定の注意:** CI・発行workflowは.NET 10 SDKを指定し、発行時のフレームワークも`net10.0-windows10.0.17763.0`に固定されている。一方、アプリと`global.json`は.NET 11を指定しており、設定が不一致。workflowの修正と実行確認が必要。
- workflowでの回避策やチェックの実行結果など、GitHub Actionsのトラブルシューティングと未確認事項は[開発ガイド](docs/development.md)を参照。
- リポジトリ設定でDependency graphとCode scanning/CodeQLを有効にする。Branch protectionまたはRulesetで`Build, test, and coverage`、`CodeQL analysis`、`Dependency review`をRequired status checksに指定する。
- GitHub Actionsの`coverage-report` artifactからCobertura形式のレポートをダウンロードできる。PRコメントへの自動投稿やカバレッジ率の閾値は設定していない。

## 関連ドキュメント

- [詳細仕様・ロードマップ](docs/specification.md)
- [開発環境とVisual Studioデバッグ手順](docs/development.md)
- [テストガイド](docs/testing.md)
