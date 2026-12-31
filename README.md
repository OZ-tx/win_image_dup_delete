# Windows画像重複整理アプリ

## 概要

Windowsネイティブアプリとして、指定フォルダー内の画像ファイルを分析し、重複候補を利用者が確認して安全に整理する。完全一致検出に加え、CPUまたはCUDA対応NVIDIA GPUを使った類似画像候補の検出も任意で利用できる。分析結果DBによる再実行の高速化は後続フェーズで追加する。

## 仕様

詳細な機能要件、操作フロー、安全性、性能・メモリ方針、データベース、検証方針、今後のロードマップは[仕様書](docs/specification.md)を参照してください。

## 開発ロードマップ

### Phase 0：基盤と設計（実装済み）

WinUI 3 / C# / .NET 10 / MSIX、SQLite基盤、レイヤー分離、画像形式の選別、メモリ方針を整備。Developer Mode有効化後のMSIX起動を確認済み。

### Phase 1：完全一致MVP（実装済み）

再帰スキャン、サイズ絞り込みとSHA-256、最大4並列処理、安全なファイル整理、サムネイル比較と選択UIを実装。アプリビルドと36件の自動テストが成功。詳細と確認状況は[仕様書](docs/specification.md)を参照。

### Phase 2：類似画像判定（オプション、実装済み）

DCT知覚ハッシュのCUDA/GPUおよびCPU計算、Hamming距離検索に加え、CPUモードでは設定画面からORB/Visual Vocabularyによるトリミング候補検索とSSIM詳細比較を個別に有効化できます。100%しきい値はpHash一致を表し、追加の類似解析は実行しません。ビルド・機能テストの状況は[仕様書](docs/specification.md)を参照。

### Phase 3：DBキャッシュと再実行の高速化（未着手）

未変更ファイルの分析結果再利用、変更追跡、キャッシュ再構築・削除を実装する。

### Phase 4：性能・メモリ制御（未着手）

メモリ上限設定UIと上限に応じた並列度・バッファ制御を実装し、大量データで性能を測定する。

## テスト方針

仕様に対する詳細なテスト観点は[仕様書](docs/specification.md#11-検証方針)を参照。自動テストとビルドの実行方法は次の通り。

## 開発・検証

- .NET 10 SDKとWindows App SDK対応のWindows開発環境が必要。
- ソリューション全体のビルド：`dotnet build WinImageDupDelete.slnx`
- テストとカバレッジ収集：`dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --collect:"XPlat Code Coverage"`
- 書式検証：`dotnet format WinImageDupDelete.slnx --verify-no-changes --no-restore`
- MSIXの生成・端末へのインストールには、開発者モードまたは信頼済み証明書による署名が必要。
- Visual StudioでのMSIXデバッグ設定と構成不整合の対処は[開発ガイド](docs/development.md)を参照。

### GitHub Actions

- `.github/workflows/ci.yml`は`main`を対象とするPull Requestの作成・更新時と、`main`へのpush時（Pull Requestのマージを含む）にWindows上のReleaseビルド、書式検証、xUnitテスト、Coberturaカバレッジartifactの生成を行う。cronや手動実行では起動しない。
- CodeQLでC#コードを解析し、Pull Requestと`main`へのpush時にセキュリティ検査を実行する。
- Pull Requestでは依存関係レビューを行い、中程度以上の既知脆弱性を含む依存更新を失敗として扱う。
- リポジトリ設定でDependency graphとCode scanning/CodeQLを有効にする。Branch protectionまたはRulesetで`Build, test, and coverage`、`CodeQL analysis`、`Dependency review`をRequired status checksに指定する。
- GitHub Actionsの`coverage-report` artifactからCobertura形式のレポートをダウンロードできる。PRコメントへの自動投稿やカバレッジ率の閾値は設定していない。

## 関連ドキュメント

- [詳細仕様・ロードマップ](docs/specification.md)
- [開発環境とVisual Studioデバッグ手順](docs/development.md)
