# 開発環境とデバッグ

> 対象: `OZ-tx/win_image_dup_delete`  
> 対象技術: C# / .NET 11 / WinUI 3 / GitHub Actions / xUnit / CodeQL<br>
> 記録の性質: 発生ログ、現行workflowの設定、および再実行の確認状況を整理したもの。設定ファイルで確認できた対応と、Actions実行ログで成功を確認できた結果は区別して記載する。

## 1. 背景と目標

- PR作成・更新時にビルド、フォーマット、テスト、カバレッジ、CodeQL、依存関係レビューを行う。
- PRが存在しない開発ブランチへのpushではCIを起動せず、Actionsの不要な実行を抑える。
- `main`更新後にWindows x64向けの配布用EXEを発行する。希望する配布形態は**単一EXE**。
- `main`はRulesetでPR経由の変更と必須チェックを要求する。

## 2. プロジェクトと環境

| 項目 | 内容 |
|---|---|
| リポジトリ | `OZ-tx/win_image_dup_delete` |
| ソリューション | `WinImageDupDelete.slnx` |
| アプリ | `src/WinImageDupDelete.App/WinImageDupDelete.App.csproj` |
| テスト | `tests/WinImageDupDelete.Tests/WinImageDupDelete.Tests.csproj` |
| 対象フレームワーク | アプリ: `net11.0-windows10.0.17763.0`、Core・Infrastructure・テスト: `net11.0` |
| ターゲットCPU | `win-x86`, `win-x64`, `win-arm64` |
| Windows App SDK | `2.7.2`（提示されたcsproj） |
| CIランナー | `windows-latest`（ビルド・CodeQL）、`ubuntu-latest`（Dependency review） |
| 現在のSDK設定 | `global.json`で`11.0.101`、`latestFeature`ロールフォワードを指定 |
| 過去のエラーログの.NET SDK | `10.0.405` |

アプリは`UseWinUI=true`、`EnableMsixTooling=true`。Releaseの`PublishReadyToRun`はcsproj上で`true`、`PublishTrimmed=false`。MSIX関連の開発設定を維持しつつ、配布時のみ非パッケージ・自己完結型を指定する方針。

## 3. 発生した問題と対処

### キャッシュ更新の回帰テスト

`dotnet test`で実行するxUnitテストは、SQLiteと合成ファイルを用いて完全一致スキャン・類似スキャン間のキャッシュ無効化と再生成を検証する。類似画像デコーダーはテスト用に差し替えるため、このテストだけではWinUIやWindowsの画像デコードは検証しない。

実アプリのスキャン処理とWindows画像デコーダーを含む確認には、Windowsの対話デスクトップとMSIX開発環境で`$env:WIN_IMAGE_DUP_RUN_UI_TESTS='1'; dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "FullyQualifiedName~CacheUiSmokeTests"`を実行する。既存のアプリが起動中の場合は安全のためテストを開始しない。実行後は`Remove-Item Env:\WIN_IMAGE_DUP_RUN_UI_TESTS`で環境変数を解除する。テスト専用のDebugビルドと一時画像・一時DBを使用し、同じサイズ・更新日時の内容変更後にSHA-256の更新、pHashの無効化と再生成を確認する。通常の分析DBや設定は変更しない。このUIテストは明示的に有効化しない限りスキップし、現在のCIでは実行しない。

### レイアウト例外の診断出力

Debugビルドでデバッガーを接続すると、スキャンの設定・処理段階・結果のグループ数とカード数、および`LayoutCycleException`の情報を`[ScanDiag`で始まる行として出力する。診断はDebugビルド限定で、ログファイルの作成や外部送信は行わない。

1. Visual StudioでDebug構成を選び、デバッグを開始する。
2. 「表示」→「出力」を開き、「出力元の表示」で「デバッグ」を選択する。
3. 問題を再現し、例外で停止したら出力ウィンドウの`[ScanDiag`行をスキャン開始から例外までコピーする。停止後は無理に処理を続行する必要はない。
4. 診断行の時刻はUTC、`thread`はマネージドスレッドID。進捗の通知とUIへの反映は別々に記録するため、画面表示が実際の処理段階より遅れている場合も区別できる。

通常の診断行には画像名やファイルパスを含めない。ただし、例外のメッセージやスタックトレース、Visual Studioの他の出力にはパス等が含まれる可能性があるため、共有前に確認し、必要な情報以外は伏せる。

`thumbnailStarted`、`thumbnailSucceeded`、`thumbnailFailed`、`thumbnailCancelled`はアプリ起動からのサムネイル読み込み回数。`例外通知時の現在のスタック`は通知を受け取った時点のスタックであり、レイアウト異常の発生元を必ず示すものではない。

サムネイル読み込みの影響を切り分けるには、Debug構成の通常のパッケージ起動プロファイルで同じデータ・設定をスキャンし、次に「オプション...」の「デバッグ設定」で「サムネイルを無効化」をオンにして保存し、同じスキャンを行う。設定は次回スキャン開始時に適用され、カードを生成するがプレビューは読み込まない。診断中の誤操作を防ぐため、そのスキャン結果ではファイル整理ボタンが無効になる。キャンセル時は設定を変更せず、診断設定はアプリ終了時に破棄する。両方の結果と`[ScanDiag`行を比較する。診断モードで例外が消えても、原因を単独で確定できるわけではない。オプションボタンは通常ビルドでも表示し、デバッグ設定はDebugビルドでのみ表示する。バックアップ設定の詳細は[仕様書](specification.md#6-分析結果dbと再利用)を参照。

### 3.1 ReadyToRunと復元・ビルド設定

- 過去のCIで`NETSDK1094`（ReadyToRun関連）の問題を調査。
- CIの復元・ビルド時に`-p:PublishReadyToRun=false`を指定する方針とした。

```powershell
dotnet restore WinImageDupDelete.slnx -p:PublishReadyToRun=false
dotnet build WinImageDupDelete.slnx --configuration Release --no-restore -p:PublishReadyToRun=false
```

**注意:** `--no-restore`を使用する場合、前段の復元条件とビルド条件を整合させる。配布時にも当面`PublishReadyToRun=false`を指定する。

### 3.2 Git SHA-256とSourceLinkのビルドエラー

ログ: [Actions run 52866566746](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52866566746/job/163661228239)

```text
Microsoft.SourceLink.GitHub.targets(36,5): error:
The value of SourceRoot.RevisionId ... is not a valid commit hash:
'2da9dd172035373d8fbe6fc32c719bceae73c2af36371051d9ca4fc340883739'
```

- `WinImageDupDelete.Core.csproj`のビルドで発生。
- 表示されたリビジョンIDは64桁で、Git SHA-256形式に一致する。
- SourceLink側のSHA-256リビジョン取り扱い問題が疑われる。関連するMicrosoftのIssueでも同様のエラーと`EnableSourceLink=false`の回避策が報告されている。
- **設定済みの暫定対処**: 現行CIと発行workflowでジョブ環境変数およびrestore/build/publish引数に`EnableSourceLink=false`を指定している。

```yaml
env:
  EnableSourceLink: 'false'
```

これはソースと成果物の関連付け情報を無効化する暫定措置であり、将来は解除を検討する。workflow設定への反映は確認済み。**この設定でSourceLinkエラーが解消したかのActions再実行結果は未確認。**

### 3.3 Dependency reviewの実行不可

ログ: [Actions run 52765609404](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52765609404/job/163317098155)

```text
Error: Dependency review is not supported on this repository.
Please ensure that Dependency graph is enabled.
```

- リポジトリの**Dependency graphを有効化**した。
- ユーザーから**エラーが消えた**と報告あり。**解消確認済み**。
- `Dependabot alerts`は必須ではないが有効化推奨。`security updates`と`version updates`は任意。実際の設定状態は未確認。

### 3.4 Dependency reviewのNode.js 20警告

```text
Node.js 20 is deprecated. The following actions target Node.js 20
but are being forced to run on Node.js 24.
```

- 現行`ci.yml`では`actions/dependency-review-action`をSHA固定の**v5.0.1**に更新済み。
- SHA: `actions/dependency-review-action@bbc44d14a204704ccc493733616cd1e93a0321ec`。
- workflow設定への反映は確認済み。**Node.js 20警告が消えたかの再実行結果は未確認。**
- 別途`punycode`の非推奨警告も発生したが、Dependency graph無効エラーとは区別した。

### 3.5 CUDA実機テストがCIで失敗

ログ: [Actions run 52878858467](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52878858467/job/163702373349)

```text
CudaPerceptualHashComputerTests.ComputeHashes_MatchesCpuBackendOnCudaDevice [FAIL]
$XunitDynamicSkip$CUDA hardware is unavailable: CUDA対応GPUが見つかりません。
Failed: 1, Passed: 60, Skipped: 0, Total: 61
```

- 標準Windows CI環境にCUDA対応GPUがなく、GPU実機を前提とするテストが失敗。
- `$XunitDynamicSkip$`がエラー本文に現れたが、実際の集計は**Skipped: 0**。動的スキップの仕組みとテストランナーの組み合わせは別途確認が必要。
- **設定済みの対処**: GPU実機テストに`Category=RequiresCuda`を付け、現行CIのテスト実行では`Category!=RequiresCuda`で除外している。

```csharp
[Fact]
[Trait("Category", "RequiresCuda")]
public void ComputeHashes_MatchesCpuBackendOnCudaDevice()
{
    // 既存のテスト本体
}
```

```powershell
dotnet test tests/WinImageDupDelete.Tests/WinImageDupDelete.Tests.csproj `
  --configuration Release --no-build --no-restore `
  --filter "Category!=RequiresCuda" `
  --collect:"XPlat Code Coverage" --results-directory TestResults
```

ローカルCUDA搭載PCでは全テスト、または`--filter "Category=RequiresCuda"`でGPUテストのみを実行する。CI設定への反映は確認済み。**除外後のActions実行が成功したかは未確認。**

## 4. CI/CDの最終設計方針

### 4.1 実行イベント

| イベント | Build/Test/Coverage | CodeQL | Dependency review | EXE発行 |
|---|---:|---:|---:|---:|
| PRのない開発ブランチへpush | なし | なし | なし | なし |
| `main`向けPRを作成 | 実行 | 実行 | 実行 | なし |
| 開いているPRの元ブランチへpush | 実行 | 実行 | 実行 | なし |
| PR再オープン | 実行 | 実行 | 実行 | なし |
| `main`更新（通常はPRマージ） | なし | なし | なし | 実行 |

`pull_request.branches: [main]`は**マージ先**の指定。PR作成・更新には`opened`、`synchronize`、`reopened`を使う。`push: main`自体は直接pushとPRマージを区別しないため、Rulesetで直接pushを制限する。

### 4.2 ファイル分割

```text
.github/workflows/
  ci.yml       # PR時のBuild/Test/Coverage・CodeQL・Dependency review
  publish.yml  # main更新時のEXE発行
```

旧`dependency-review.yml`を別ファイルで残すと重複実行の恐れがあるため、Dependency reviewを`ci.yml`へ統合する場合は削除する。

`ci.yml`の主要トリガー:

```yaml
on:
  pull_request:
    branches: [main]
    types: [opened, synchronize, reopened]

concurrency:
  group: ci-${{ github.event.pull_request.number }}
  cancel-in-progress: true
```

`publish.yml`の主要トリガー:

```yaml
on:
  push:
    branches: [main]
```

### 4.3 CI処理順

1. `actions/checkout`でソースを取得。
2. `actions/setup-dotnet`で`global.json`に基づく.NET SDKを用意。CodeQL・発行ジョブでも同じファイルを参照する。
3. `dotnet restore`に`-p:PublishReadyToRun=false`と`-p:EnableSourceLink=false`を指定。
4. `dotnet build --configuration Release --no-restore`にも同じ2つのプロパティを指定。
5. `dotnet format --verify-no-changes --no-restore`。
6. `dotnet test --no-build --no-restore --filter "Category!=RequiresCuda" --collect:"XPlat Code Coverage"`。
7. `coverage.cobertura.xml`をArtifactへ保存。
8. CodeQLとDependency reviewは別ジョブとして実行。

## 5. Windows x64単一EXE発行

- 対象: `src/WinImageDupDelete.App/WinImageDupDelete.App.csproj`。
- 発行条件: `main`更新時。
- `.github/workflows/publish.yml`に発行手順を設定済み。発行条件は`main`へのpush、出力先は`publish/win-x64`、`SingleFilePublish=true`と`PublishSingleFile=true`を指定する。
- 現行workflowの主な発行コマンド:

```powershell
dotnet publish src\WinImageDupDelete.App\WinImageDupDelete.App.csproj `
  --configuration Release `
  --framework net11.0-windows10.0.17763.0 `
  --runtime win-x64 `
  --self-contained true `
  --output publish/win-x64 `
  -p:Platform=x64 `
  -p:SingleFilePublish=true `
  -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=true `
  -p:EnableMsixTooling=true `
  -p:PublishSingleFile=true `
  -p:IncludeAllContentForSelfExtract=true `
  -p:PublishTrimmed=false `
  -p:PublishReadyToRun=false `
  -p:EnableSourceLink=false
```

- `WinImageDupDelete.App.exe`の存在を確認後、`WinImageDupDelete-win-x64`という名前でEXEのみをArtifactへ保存する設定。
- Windows App SDKの単一ファイル方式は、**配布するEXEが1つ**でも、初回起動時に依存ファイルを展開する方式。展開不要の完全単一バイナリとは異なる。
- .NET 11で同等のローカル発行とEXE生成を確認した。現在の`IncludeAllContentForSelfExtract=true`では`NETSDK1244`警告が出る。既存の展開方式を維持しており、変更には別途互換性と起動の確認が必要。
- 発行workflowとEXE存在確認は実装済み。**Actions上の発行成功、Artifactの取得、および別PCでの起動は要検証。**

## 6. Rulesetとセキュリティ

`main`に対して以下を推奨。

- `Require a pull request before merging`: ON（個人開発のため承認数0を想定）
- `Require status checks to pass`: ON
- 必須チェック: `Build, test, and coverage`、`CodeQL analysis`、`Dependency review`
- `Block force pushes`: ON
- `Restrict deletions`: ON
- `Restrict updates`: OFF（PRマージを阻害しないため）
- `Require branches to be up to date before merging`: ON推奨（main更新時の再チェックに注意）
- `Publish Windows EXE`は**マージ後**の処理なのでPRの必須チェックにはしない。

Dependency graphは有効化済み。Dependabot alertsは推奨したが有効化の確認は取れていない。

## 7. 変更の確認状況

| 項目 | 状態 | 根拠・次の確認 |
|---|---|---|
| Dependency graph有効化 | **確認済み** | ユーザーがエラー消失を報告 |
| Node.js 20警告へのAction更新 | **設定反映済み・実行結果要検証** | v5.0.1へ更新済み。新しい実行ログで警告の有無を確認 |
| SourceLinkのSHA-256回避 | **設定反映済み・実行結果要検証** | restore/build/publishへ`EnableSourceLink=false`を指定済み。再実行ログで確認 |
| PRイベントへのCI集約 | **設定反映済み・実行結果要検証** | `ci.yml`はPRイベントのみ。PR作成・追加push・PRなしpushを確認 |
| CUDA実機テストの除外 | **設定反映済み・実行結果要検証** | テストTraitとCI filterを設定済み。CI集計で確認 |
| Windows x64単一EXE | **workflow実装済み・発行と起動は要検証** | 発行成功・Artifact・別PC起動を確認 |
| Ruleset必須チェック | **推奨設定・要確認** | PR画面のマージ制限を確認 |

## 8. 再検証チェックリスト

- [ ] PRなしブランチへのpushではCIが起動しない。
- [ ] `main`向けPRの作成・追加push・再オープンで3つのチェックが実行される。
- [ ] `dotnet restore` / `build` / `format`が成功する。
- [ ] `EnableSourceLink=false`適用後にSourceLinkの`SourceRoot.RevisionId`エラーが再発しない。
- [ ] CUDA実機テスト除外後の集計で`Failed: 0`となる。
- [ ] カバレッジArtifactが生成される。
- [ ] CodeQLとDependency reviewが成功する。
- [ ] 必須チェック失敗中はPRをマージできない。
- [ ] `main`へのマージ後、発行ワークフローが実行される。
- [ ] EXEが1つArtifactに保存され、別のWindows x64 PCで起動できる。

## 9. 参考資料・実行ログ

### 実行ログ
- [Dependency reviewの設定エラー](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52765609404/job/163317098155)
- [SourceLinkのSHA-256エラー](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52866566746/job/163661228239)
- [CUDAテスト失敗](https://github.com/OZ-tx/win_image_dup_delete/actions/runs/52878858467/job/163702373349)

### 公式資料など
- [GitHub Actionsのワークフロートリガー](https://docs.github.com/ja/actions/how-tos/write-workflows/choose-when-workflows-run/trigger-a-workflow)
- [GitHub Actionsワークフロー構文](https://docs.github.com/actions/learn-github-actions/workflow-syntax-for-github-actions)
- [Windows App SDK: WinUI 3非パッケージ配布と単一EXE](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app#single-file-exe)
- [MicrosoftのSourceLink/SHA-256関連Issue](https://github.com/microsoft/aspire/issues/21735)
- [xUnit v3の動的スキップに関するIssue](https://github.com/xunit/xunit/issues/3101)

---

**記録上の原則:** 実際に解消したことが報告された問題と、提案しただけの修正を混同しない。今後のCIログを確認して、この文書の「要検証」を更新する。


## Visual StudioでWinUI/MSIXアプリをデバッグする

1. `WinImageDupDelete.slnx`を**ソリューションとして**開く（フォルダーを開くのではない）。
2. ソリューション エクスプローラーで`WinImageDupDelete.App`プロジェクトをスタートアップ プロジェクトに設定する。
3. 起動プロファイルに`WinImageDupDelete.App (Package)`を選ぶ。MSIXパッケージとして配置してデバッグするプロファイルである。`(Unpackaged)`は異なる起動方式であり、MSIXデバッグの代わりにはならない。
4. Configuration Managerで構成を`Debug`、プラットフォームを実行環境に合わせて選ぶ（通常はx64）。アプリプロジェクトの**Build**と**Deploy**を有効にする。
5. ソリューションを再読み込みしてからF5で起動する。ソリューションやプロジェクトの構成を変更した後は、Visual Studioを再読み込みして古い構成キャッシュを使わないようにする。

このリポジトリでは、`WinImageDupDelete.slnx`のアプリプロジェクトに`<Deploy />`を指定している。MSIXデバッグに必要な配置対象指定である。アプリプロジェクトは`AnyCPU`、`x86`、`x64`、`ARM64`のプラットフォームと、`win-x86`、`win-x64`、`win-arm64`のRuntime Identifier（RID）を定義している。ソリューション構成、プロジェクトの`Platforms`、Configuration ManagerのBuild/Deploy設定を変更するときは、互いに整合していることを確認する。

## よくあるエラー

### `CS2005: Missing file specification for '/win32icon:"'`

`ApplicationIcon`に改行や余分な空白を含むパスが設定されると、共有コンパイラーを使わないビルドなどでアイコンの引数が正しく渡らない場合がある。アプリプロジェクトでは既存の`Assets\AppIcon.ico`を1行のプロパティ値として指定する。次のビルドで確認できる。

```powershell
dotnet build src\WinImageDupDelete.App\WinImageDupDelete.App.csproj --configuration Release --no-restore -p:UseSharedCompilation=false -p:PublishReadyToRun=false -p:EnableSourceLink=false
```

ローカルで上記ビルドを確認した。CI・CodeQL・発行は`global.json`に基づく.NET 11 SDKのセットアップに変更しているが、GitHub Actionsでの実行結果は変更を反映した後に確認する。

### `The project needs to be deployed before we can debug`

MSIXデバッグに必要な配置が構成されていない。Configuration Managerでアプリプロジェクトの**Deploy**を有効にし、ソリューション内のアプリプロジェクトに`<Deploy />`があることを確認する。設定変更後はソリューションを再読み込みする。

### `NETSDK1047`（assetsに`net11.0-windows.../win-x64`などのターゲットがない）

ビルドで要求されたRIDがNuGet復元の資産ファイルに含まれていない。アプリの`.csproj`に使用するRIDが`RuntimeIdentifiers`として宣言されているか確認し、復元してから再ビルドする。

```powershell
dotnet restore src\WinImageDupDelete.App\WinImageDupDelete.App.csproj
dotnet build WinImageDupDelete.slnx --configuration Debug
```

### ソリューションとプロジェクトの構成が一致しない

Visual Studioが報告する有効な構成（例：`Debug|x86`、`Debug|x64`、`Debug|ARM64`）と、Configuration Managerでアプリに割り当てた構成を照合する。`Any CPU`を使う場合は、アプリプロジェクトの`Platforms`にも`AnyCPU`が含まれている必要がある。プラットフォームを追加・削除した場合は、ソリューション構成、プロジェクト設定、RID一覧を一緒に更新し、ソリューションを再読み込みして確認する。
