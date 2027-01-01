# テストガイド

この文書は、リポジトリに存在するテストの目的、確認内容、実行方法、配置方針をまとめたものです。仕様そのものは[仕様書](specification.md)、開発環境は[開発ガイド](development.md)を参照してください。テストの成功は、記載した入力・環境での確認を意味し、すべてのデータや実行環境に対する保証ではありません。

## 1. テスト戦略

1. **安全な整理を優先**: 手動・自動選択で各グループに残るファイルを確保し、整理時には変更済みファイルの拒否と移動先の上書き防止を検証する。
2. **判定・設定の単体テスト**: 拡張子、類似度、選択、優先順位、メモリ・バックアップ設定の境界値、不正値、同値、キャンセルを小さな入力で確認する。
3. **実ファイル・SQLiteを使う統合テスト**: 一時フォルダーと一時DBを作り、スキャン、キャッシュ再利用・更新、移動、バックアップ、スキーマ移行を確認する。類似画像テストの多くはテスト用デコーダーを使う。
4. **実アプリのUI統合テスト**: 明示的に有効化した場合のみ、隔離されたデータとテスト専用ビルドでWinUIアプリを起動し、設定、スキャン、選択、メモリ中止などを確認する。内部のイベントハンドラーや状態にもアクセスするため、外部操作だけのブラックボックスE2Eではない。
5. **実機依存・負荷の測定**: CUDAのCPU/GPU一致テストは対応GPUが必要。性能テストは明示実行で合成データ5,000件を使い、時間とプロセスメモリを記録する。性能値は合否閾値ではない。

単体テスト、実DBを使う統合テスト、実アプリのUI統合テスト、実機・性能測定を分け、それぞれで確認していない範囲を補う。ネットワークや利用者の実画像に依存するテストは前提としない。

## 2. ファイル階層とデータの配置

```text
src/
  WinImageDupDelete.Core/                 判定・選択・メモリ等のロジック
  WinImageDupDelete.Infrastructure/       SQLite、ファイル整理、OpenCV、CUDA、OS連携
  WinImageDupDelete.App/                  WinUI画面・サムネイル

tests/
  WinImageDupDelete.Tests/               xUnitテストプロジェクト
	WinImageDupDelete.Tests.csproj       Infrastructureを参照（Coreは推移参照）
	*Tests.cs                           対象機能ごとのテストとテスト用ヘルパー
	CacheUiTestGuard.cs                  UIテスト隔離先の検証ロジック
  UiTests/
	CacheUiTestFixture.cs                実アプリ内で動くUI試験シナリオ
	CacheUiTest.targets                  Debugのテスト専用ビルドへフィクスチャを追加
```

- テストプロジェクトは製品の`src`とは別の`tests`配下に置き、`WinImageDupDelete.slnx`に登録する。新しい単体／統合テストも、適切な既存プロジェクトを優先して対象機能ごとの`*Tests.cs`へ追加する。
- テストプロジェクトはアプリ全体を参照せず、サムネイル制御の`ThumbnailLoad.cs`のみリンクしている。`CacheUiTestFixture.cs`と`CacheUiTestGuard.cs`は`CacheUiTest.targets`による**テスト専用Debugビルド**でアプリに取り込む。通常のアプリビルドにはフィクスチャを含めない。
- ファイル・DBのテストは原則、GUID付き一時フォルダーをテストごとに作り、その中の`source`／`destination`、`photos`、`analysis.db`などを用意して終了時に後片付けする。フォルダーの内外や再帰構造が仕様上重要な場合は、テスト内で必要な階層を作る。テスト入力の画像拡張子は、バイト一致テストでは必ずしも実際にデコード可能な画像ではない。
- UI試験は専用の一時ルートに`Images\first.bmp`、`Images\second.bmp`、比較用の`vertical.bmp`、隔離DBと通信・結果ファイルを作る。起動トークン、マーカーファイル、パスとプロセスを検証し、通常DBへのフォールバックはしない。画像とDBは隔離され、メモリ・自動選択などのテスト設定はテスト専用の保存先を使う。起動時に既存のローカル設定を読む処理は残っている。
- UI試験は既にアプリが起動している場合に開始せず、不明なプロセスを強制終了しない。安全に所有・終了を確認できない場合は一時成果物を残して失敗を報告する。手動で片付ける場合も対象パスとプロセスの所有を確認する。
- `bin`、`obj`、`TestResults`、カバレッジ結果は生成物であり、テストコードや恒久的な入力データの置き場ではない。

## 3. 実行方法

### 前提

WindowsとVisual StudioのWinUI/MSIX開発環境、および`global.json`で指定された.NET 11.0.101 SDK（`latestFeature`ロールフォワード）が必要。アプリ、Core、Infrastructure、テストはすべて.NET 11を対象とする。テストプロジェクトはxUnit 2.9.3とVisual Studio用アダプター3.1.4を使う。GPUテストには対応するCUDA GPU・ドライバーが別途必要。

Visual Studioではソリューションをビルドし、**テスト > テスト エクスプローラー**から対象を選択して実行・デバッグできる。Theoryの各入力は個別ケースとして表示される。通常はUI・性能テストが明示的にスキップされる。これらをテスト エクスプローラーで有効化するには、環境変数が**テスト検出時と実行時**の両方に伝わるよう設定し、再検出する必要がある。このリポジトリには専用の`.runsettings`を用意していない。確実な明示実行には、以下のVisual Studioターミナル等のPowerShellコマンドを使う。

### 通常テスト・カバレッジ

```powershell
dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "Category!=RequiresCuda"
dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "Category!=RequiresCuda" --collect:"XPlat Code Coverage"
```

フィルターはCUDA実機テストを除外する。UI・性能テストは環境変数未設定ならスキップされる。カバレッジは実行されたコードの範囲であり、正しさや十分なテストを単独で証明しない。ソリューションのビルドは`dotnet build WinImageDupDelete.slnx`、書式検証は`dotnet format WinImageDupDelete.slnx --verify-no-changes --no-restore`。

### 実アプリのUI統合テスト

Windowsの対話可能なデスクトップ、MSIX開発環境が必要。先に通常アプリを閉じ、他のUIテストと並列実行しない。MSIXのテスト用ビルド・起動後、通常のDebugビルドの復元を試みる。Visual Studio上で同じアプリをデバッグ中に実行しない。

```powershell
$env:WIN_IMAGE_DUP_RUN_UI_TESTS = '1'
dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "FullyQualifiedName~CacheUiSmokeTests"
Remove-Item Env:\WIN_IMAGE_DUP_RUN_UI_TESTS
```

実行に失敗しても環境変数を解除し、エラーに記載されたプロセスと一時ファイルを確認する。テストの一部はサムネイルを無効にした診断モードで整理ボタンの無効化を確認し、後半は通常プレビューを有効にして専用一時ディレクトリ内でファイル移動を行う。ごみ箱操作は実行しない。

### 合成データによる性能・メモリ測定

```powershell
$env:WIN_IMAGE_DUP_RUN_PERF_TESTS = '1'
dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "FullyQualifiedName~ScanPerformanceTests" --logger "console;verbosity=detailed"
Remove-Item Env:\WIN_IMAGE_DUP_RUN_PERF_TESTS
```

完全一致・pHashの測定は一時領域に8KiB×5,000件を作るため、約39MiB以上の空きとファイル作成時間が必要。完全一致の低／高予算処理、SQLiteを使うCPU pHash解析の初回／再実行を順に測定し、結果の整合性と再実行時のデコード省略を確認する。pHashのRGBA入力は合成する。

詳細比較の別測定は160×160の合成PNG 50件を使い、SSIM・ORB無効でキャッシュなし、4MiBの順にOpenCVデコード・エッジ比較を測る。候補グループと異なるSHA値は人工的に与え、実データのSHAや候補分布は再現しない。結果とデコード回数を比較する。今回の環境では2,450回・1,462msに対し50回・39ms、専有コミット量のサンプルピークはそれぞれ124,129,280・125,165,568バイトだった。20ms間隔の値はいずれも**テストプロセス全体のサンプルピーク**であり、WinUIアプリや厳密なメモリ上限の証明ではない。OSのファイルキャッシュや他プロセスを制御せず実行順も固定のため、数値を公平な速度比較や性能保証に使わない。CUDA、実画像のWindowsデコードやORBは測定しない。

### CUDA実機テストとCI

CUDAテストは`Category=RequiresCuda`として分類される。対応環境で`dotnet test tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj --filter "Category=RequiresCuda"`を実行する。GPU未使用の結果だけではCUDA経路の正しさを保証できない。CUDAを初期化できない場合、テストは`SkipException.ForSkip`で実行時スキップを試みるが、xUnit・アダプター間の互換性によっては期待どおりに表示されない場合があるため、結果を確認する。

`.github\workflows\ci.yml`は`main`向けPRでWindowsのReleaseビルド、書式、CUDA実機テストを除外したテスト、Cobertura収集を実行する設定で、UI・性能テストは通常オプトインされない。CodeQLと依存関係レビューは別ジョブ。CI・CodeQLは`global.json`に基づいて.NET SDKをセットアップする。設定があることと、変更後のActionsで成功したことは区別する。

## 4. テスト別の目的と確認内容

以下はクラス／メソッド単位のカタログ。`[Theory]`の複数入力は1行にまとめる。記載のない条件まで網羅するものではない。

### 入力・完全一致・キャッシュ利用

#### `SupportedImageFormatsTests`

| テスト | 目的・確認内容 |
|---|---|
| `IsSupportedPath_ReturnsTrueForSupportedExtensions` | JPG/JPEG、PNG、WEBP、BMP、GIF、TIF/TIFFの拡張子を受け付け、大文字も扱う。画像の実デコードはしない。 |
| `IsSupportedPath_ReturnsFalseForUnsupportedOrMissingPaths` | TXT、二重拡張子、空・nullを対象外とする。 |

#### `DuplicateScannerTests`

| テスト | 目的・確認内容 |
|---|---|
| `ScanAsync_LowMemoryBudgetPreservesDuplicateResults` | 低予算と通常予算でハッシュ数、同一グループの値・パス、エラーなしを比較する。実際のメモリピークは測らない。 |
| `ScanAsync_GroupsFilesWithIdenticalBytesRecursively` | 再帰したJPG/PNGの同じバイト列を1グループにまとめ、TXTを除外する。 |
| `ScanAsync_DiscardsPerceptualHashWhenCachedMetadataOrShaDoesNotMatch` | サイズ・更新日時・方式バージョン・SHA欠落の各不一致時にpHashを破棄し、現在のSHAを保存する。 |
| `ScanAsync_RehashesChangedFilesAndRetainsOnlyValidPerceptualHashes` | サイズ・日時を保った内容変更を再検出し、変更側のpHashを破棄、未変更側を保持する。 |
| `ScanAsync_UpdatesCachedUniqueSizeWithoutHashingUncachedUniqueSize` | 内容が変化した一意サイズのキャッシュ済みファイルのSHA更新・pHash破棄、未キャッシュの一意サイズファイルのハッシュ・保存省略と進捗を確認する。サイズ更新自体は個別にアサートしない。 |
| `ScanAsync_UnchangedCachedFilePreservesAnalysisRecord` | 未変更の保存レコードを維持する。 |
| `ScanAsync_ReportsUnreadableCachedFileInsteadOfUsingOldHash` | 読み取れないキャッシュ済みファイルは旧SHAで成功扱いせず、対象パスをエラーとして報告する。 |
| `ScanAsync_GroupsEmptyImageFiles` | 空ファイル2件をサイズ0の同一グループとして扱う。 |
| `ScanAsync_DoesNotHashImagesWithUniqueFileSizes` | サイズが一意な未キャッシュ画像はハッシュを省略する。 |
| `ScanAsync_DoesNotGroupDifferentBytesWithTheSameSize` | 同サイズでも内容の異なる2件は重複にしない。 |
| `ScanAsync_ReportsProgressAndFindsDuplicates` | 列挙・ハッシュ進捗と重複グループの存在を確認する。全イベント順序は保証しない。 |
| `ScanAsync_ThrowsWhenCancellationIsRequested` | 事前キャンセルが例外として伝播する。 |

### 類似度・画像解析

#### `SimilarityThresholdPolicyTests`

| テスト | 目的・確認内容 |
|---|---|
| `GetMaximumHammingDistance_MapsPercentThresholdToDistance` | 1・84・97・99・100%の許容距離を確認する。 |
| `GetMaximumHammingDistance_RejectsPercentOutsideRange` | 0・101%を拒否する。 |
| `PercentThresholdMatchesTheDisplayedRoundedSimilarityForEveryDistance` | 距離0～64と閾値1～100の組み合わせで表示上の丸め値と距離判定の一致を確認する。 |
| `ShouldRunCpuFallback_IsFalseOnlyAtOneHundredPercent` | 1・99%ではCPUフォールバック、100%では省略する。 |
| `GetSimilarityPercent_MapsHammingDistanceToRoundedPercent` | 距離0・1・10・64の表示値を確認する。 |

#### `SimilarImageScannerTests`

| テスト | 目的・確認内容 |
|---|---|
| `ScanAsync_RespectsLowMemoryBatchAndConcurrencyWithoutChangingResults` | 低予算でデコード最大1並列・1件バッチとなり、通常予算と解析結果が一致する。3ファイルのテスト用デコーダーを使う。 |
| `Compute_ReturnsSameHashForIdenticalPixels` / `Compute_RejectsIncorrectPixelBufferLength` | 同一RGBA入力でpHashが一致し、不正バッファ長を拒否する。 |
| `ScanAsync_ExactAndSimilarScansRefreshChangedContentWithUnchangedMetadata` | 完全一致と類似解析を続け、サイズ・日時不変の内容変更時のSHA更新、pHash破棄・再計算、次回再利用を確認する。 |
| `ScanAsync_CancellationDuringDecodeDoesNotSavePartialAnalysis` | 1ファイルのデコード中キャンセルが伝播し、その解析レコードを部分保存しない。 |
| `ScanAsync_UsesCpuPHashToGroupImagesWhenNoCudaBackendIsProvided` | 明示的に指定したCPU計算器で類似2件を1グループにする。CUDA不在の実機環境そのものは検証しない。 |
| `ScanAsync_ReportsProgressWhileGroupingPerceptualHashCandidates` | 候補整理とグループ確定の進捗ステージを確認する。 |
| `ScanAsync_VerifiesContentAndReusesUnchangedPerceptualHashWithoutDecoding` | 未変更キャッシュを再利用し、2回目はデコードしない。 |
| `ScanAsync_ChangedContentWithSameMetadataRecomputesHashesAndSimilarGroups` | 同一サイズ・日時での内容変更後、pHash・SHA・類似グループを更新する。 |
| `ScanAsync_UnreadableCachedImageReportsIssueWithoutReusingHash` | 読み取り不能な画像を旧pHashで成功扱いせずエラーにする。 |
| `ScanAsync_UsesTheProvidedHashComputerInBatches` | 指定計算器を2画像の1バッチで呼ぶ。 |
| `ScanAsync_AtOneHundredPercentIncludesOnlyIdenticalPerceptualHashes` | 100%では同一pHashだけを候補とし、異なるpHashを除外する。 |
| `ScanAsync_ReportsDecoderFailuresWithoutFailingOtherFiles` | 1件のデコード失敗をパス・理由付きで報告し、他の1件は成功する。 |
| `ScanAsync_RejectsUnsupportedThreshold` | 空入力で閾値101%を渡すと例外になる。 |

#### `CpuAdvancedSimilarityAnalyzerTests` / `CudaPerceptualHashComputerTests`

| テスト | 目的・確認内容 |
|---|---|
| `AnalyzeAsync_SsimEnabled_ConfirmsNearIdenticalPerceptualCandidates` | 合成グレースケール画像のほぼ同一候補をSSIM有効時に確定する。 |
| `AnalyzeAsync_PHashCandidateWithDifferentBlackAndWhiteEdgeStructure_IsRejected` | SSIM・ORB無効時、異なる位置の円を持つ白黒画像の組は結果グループが空でエラーもない。除外理由そのものはアサートしない。 |
| `EdgeStructureSimilarity_UsesDilatedMaskCounts` / `EdgeStructureSimilarity_HandlesUnequalCountsAndMidpointRounding` | 膨張マスクのDice係数、34・35の境界、不均等な画素数と端数の丸めを検証する。 |
| `EdgeStructureSimilarity_RejectsInsufficientOriginalEdges` | 膨張前のエッジ数が片方でも12未満の場合に比較不能とする。 |
| `AnalyzeAsync_ShiftedEdge_UsesNormalizedOverlap` | 縦エッジの位置ずれで0・33・67・100を検証し、キャッシュ有無それぞれで35の判定境界を跨ぐ結果を確認する。 |
| `AnalyzeAsync_ConnectedCandidates_RejectsBelowThresholdPairWhenQualifyingEdgesFail` | A–BとB–CがpHashしきい値を満たす連結候補で、エッジが一致するA–CはpHashしきい値未満のため除外される。SSIM有効・無効を確認する。 |
| `AnalyzeAsync_PairExactlyAtPHashThreshold_IsAccepted` | pHash類似度がしきい値ちょうどのペアは除外されない。SSIM有効・無効を確認する。 |
| `AnalyzeAsync_OrbCropSearchEnabled_FindsGeometricallyMatchedCrop` | 合成画像とそのクロップをORB経路で候補化し、該当進捗を報告する。変換全般や誤検出率の保証ではない。 |
| `ComputeHashes_MatchesCpuBackendOnCudaDevice` | `Category=RequiresCuda`付きの`[Fact]`。CUDA利用時、8種類の勾配・乱数・色パターンについてCPUとGPUのハッシュ配列が一致する。利用不可時は実行時スキップを試みる。 |

#### `PerceptualImageFeatureCacheTests`

| テスト | 目的・確認内容 |
|---|---|
| `AnalyzeAsync_CachePreservesResultsAndLoadsEachImageOncePerScan` | SSIMの有無それぞれでキャッシュなしと結果・スコアを比較し、十分な容量では8画像を1回ずつ読み込み、次スキャンでは再読込する。 |
| `AnalyzeAsync_MixedCandidatesPreserveMatchesAndScores` | 類似画像とエッジを持たない画像を混ぜ、キャッシュの有無で採否とスコアが一致することを確認する。 |
| `Cache_EvictsOnlyUnpinnedEntriesAndReleasesTransientFeatures` | 容量内の保持、使用中の固定、一時領域の解放、LRU追い出しと破棄時の解放を確認する。 |
| `Cache_RecentlyUsedEntrySurvivesEviction` | 最近使った特徴を残し、最も長く使っていない特徴を追い出す。 |
| `Cache_CancellationDuringLoadDisposesImageAndRetainsNothing` | 読み込み中のキャンセル時に画像を破棄し、キャッシュに残さない。 |
| `Cache_FileChangedDuringLoadRaisesErrorAndDisposesImage` | 読み込み中の更新日時変更を検出し、画像を破棄する。 |
| `AnalyzeAsync_FileChangedAfterCachingExcludesAffectedPairs` | キャッシュ後の変更を通知し、その画像を含む候補を除外する。 |
| `AnalyzeAsync_LoadFailureReportsBothPathsAndIsNotCached` | 読み込み失敗を両パスに報告し、次スキャンで再試行する。 |

### 手動選択・自動選択

#### `DuplicateSelectionPolicyTests` / `DuplicateSelectionStateTests`

| テスト | 目的・確認内容 |
|---|---|
| `LeavesAtLeastOneFile_ReturnsExpectedResult` | 2～3件の選択可能数、全選択不可、1件グループ無効を確認する。 |
| `ThreeSimilarFilesWithoutOverlappingGroups_AllowAnyTwo` | 3件の類似グループから任意の2件を選べる。 |
| `TryToggleSelection_ReportsEveryBlockingGroupWithItsDisplayedNumber` | 全件選択を阻む完全一致・類似グループの種類と表示番号を返し、解除後は選択できる。 |
| `StartsEmptyAndToggleSelectsAndDeselectsIgnoringPathCase` | 初期空、大小文字を無視した選択・解除、取得結果を確認する。 |
| `LargeGroupAndOverlapsRemainSafeAcrossSelectionAndDeselection` | 1万件グループと重なる類似グループで、選択・解除後も最後の1件の制約を守る。時間・メモリ上限は測定しない。 |
| `SelectionAcrossGroups_ProtectsGroupsNotCurrentlyDisplayed` | 画面表示と独立した全グループの制約を確認する。 |
| `OverlappingExactAndSimilarGroupsShareStateAndProtectEveryGroup` | 同じパスを含む完全一致・類似グループで選択状態を共有し、どのグループも全選択しない。 |
| `RepeatedPathsAndGroupsReturnEachSelectedFileOnceWithFirstMetadata` | 重複パスを1回だけ返し、最初のメタデータを使用する。 |
| `UnknownAndEmptyPathsAreNotSelectedAndCannotBeToggled` | 未知・空パスを選択せず、nullは例外にする。 |
| `EmptyCollectionsAreValidAndNullCollectionsAreRejected` / `InvalidGroupsAreRejectedIncludingGroupsWithOnlyOneDistinctPath` | 空のグループ集合を許可し、nullや異なるパスが2件未満のグループ等を拒否する。 |
| `ConstructorAndSelectedResultsAreSnapshots` | 入力コレクションや後続解除が、構築時の状態・取得済み結果に影響しない。 |

#### `AutoSelectionPreferencesTests`

| テスト | 目的・確認内容 |
|---|---|
| `SerializationRoundTripsOrderedDirectionsAndSubset` | 順位・方向・部分的な条件の保存文字列と復元が一致する。 |
| `DefaultPreferencesPreserveOriginalOrderAndDirections` | 既定の解像度・サイズ・更新日時・階層の順と方向を確認する。 |
| `MalformedStoredPreferencesAreRejected` / `NullValuesAreRejected` | 不正書式、重複、条件過多、null等を拒否する。 |

#### `AutomaticSelectionPlannerTests`

| テスト | 目的・確認内容 |
|---|---|
| `PrimaryCriterionDeterminesWhichFileIsKept` | 単一の第一条件指定で、各基準に対応する残存候補を確認する。 |
| `OrderedPreferenceSupportsBothDirections` | 解像度・サイズ・日時・階層それぞれの高低／新旧／深浅の両方向を確認する。 |
| `NewestThenLowestResolutionUsesExactlyThosePriorities` | 新しい日時の後に低い解像度を比較し、未指定のサイズで順位を変えない。 |
| `ReorderingPreferencesChangesKeptFileAndOmittedCriteriaDoNotBreakTies` | 条件の順序変更が結果に反映され、未指定条件は同値判定に使われない。 |
| `OrderedPreferencesPreserveExistingSelectionsAndOverlappingGroups` / `OverlappingExactAndSimilarGroupsStaySafeAndExistingSelectionsArePreserved` | 既存マークを保持し、重複する完全一致・類似グループにそれぞれ未選択を残す。 |
| `RejectsEmptyDuplicateAndInvalidOrderedPreferences` | 空・null・同項目重複・未知条件を拒否する。 |
| `TiesUseResolutionThenSizeThenDateThenDepthThenPath` / `PrimaryCriterionPrecedesHigherPriorityFallbackAndTiesSkipPrimary` | 単一基準APIの既定フォールバック順位、同値時のパス順、第一基準優先を確認する。 |
| `MissingMetadataProtectsEveryGroupMemberAcrossOverlapsButNotIndependentGroups` / `MissingExactGroupProtectsSharedPathEvenIfOtherGroupIsComplete` | 情報欠落を含むグループと共有パスを保護し、独立したグループは処理できる。 |
| `MissingGroupsAreCountedIndividuallyIncludingSimilarGroups` | 情報欠落の完全一致・類似グループを個別に見送り件数へ含める。 |
| `ResultIsDeterministicAcrossInputOrdersAndPathCases` | 入力順・パス大小文字が異なっても同じパス集合を選ぶ。 |
| `EmptyInputsReturnAnEmptyPlan` / `RejectsNullInputsInvalidCriterionAndInvalidGroups` | 空入力は空結果、null・不正な基準やグループは拒否する。 |
| `RejectsInvalidExistingSelections` / `RejectsInvalidOrAmbiguousMetadataEvenIfNotUsedByAGroup` | 未知・重複・全件選択の既存状態や、不正・曖昧なメタデータを拒否する。 |
| `MetadataLookupAndExistingSelectionsIgnoreCase` | メタデータと既存選択のパスを大小文字を無視して照合する。 |
| `CancellationIsCheckedBeforeAndDuringProcessing` | 事前および既存選択の列挙中のキャンセルを伝播する。 |

### ファイル整理・SQLite・バックアップ

#### `FileOrganizationServiceTests`

| テスト | 目的・確認内容 |
|---|---|
| `MoveToFolder_CopiesVerifiedFileAndRemovesSource` | 一時領域内の移動で、コピー先の内容、移動元削除、一時ファイルが残らないことを確認する。 |
| `MoveToFolder_DoesNotOverwriteAnExistingDestination` | 同名の移動先がある場合、両方の内容を保持する。 |
| `MoveToFolder_RejectsFilesChangedAfterAnalysis` | 分析後に内容が変化した元ファイルを保持し、移動先を作らない。 |

これらは指定フォルダーへの移動を対象とし、Windowsのごみ箱操作を実行しない。

#### `SqliteAnalysisResultStoreTests`

| テスト | 目的・確認内容 |
|---|---|
| `InitializeAndUpsert_PersistAnAnalysisRecord` | 一時DBの初期化、レコード保存・読戻し、存在しないパスを確認する。 |
| `Initialize_CreatesNoCaseIndexAndPreservesExistingRows` | 新規・v1・既存v2 DBの初期化と再初期化、大文字小文字違いの既存行の保持、単件／一括検索とNOCASEインデックスの検索計画を確認する。 |
| `UpsertRangeAndFindByPaths_RoundTripUnsignedPerceptualHash` | `ulong.MaxValue`のpHashを一括保存・取得できる。 |
| `FindByPathAndFindByPaths_InvalidPerceptualHashReportsCacheDataError` | 不正文字・範囲外のpHashを単件／一括読み取りした場合、対象パスを含むキャッシュ固有の例外を報告する。 |
| `RemoveMissingUnderRoot_DeletesOnlyAbsentEntriesInsideSelectedRoot` | 指定ルート内の不在記録だけ削除し、存在記録とルート外を保持する。 |
| `RemoveMissingUnderRoot_CancellationKeepsExistingRecords` | 整理対象パスの列挙中にキャンセルした場合、既存記録を保持する。 |
| `DeleteAll_RemovesCachedRecords` | キャッシュ全消去の件数と取得結果を確認する。 |
| `Initialize_MigratesVersionOneSchemaAndPreservesExistingRows` | v1から移行し、既存SHAを保持してpHashをnullにする。 |

#### `AnalysisBackupPolicyTests` / `SqliteAnalysisBackupServiceTests`

| テスト | 目的・確認内容 |
|---|---|
| `IsDue_DisabledOrNotYetDue_ReturnsFalse` / `IsDue_FirstRunAndIntervalBoundary_ReturnTrue` | 無効・期限直前、初回・期限到来以降の判定を確認する。 |
| `IsDue_FutureLastSuccess_AllowsRecoveryFromClockRollback` / `IsDue_RejectsInvalidInterval` | 前回日時が未来の場合の再取得と、0・3651日の拒否を確認する。 |
| `CreateBackup_CreatesIndependentRestorableSnapshotsWithoutChangingSource` | 異なる時点の独立したバックアップ、コピーによる復元、元DBの保持を確認する。 |
| `CreateBackup_RetainsRecordsAfterLiveCacheIsCleared` | 現行キャッシュ消去後もバックアップにSHA・pHashが残る。 |
| `CreateBackup_IncludesCommittedUncheckpointedWalChanges` | チェックポイント前の確定済みWAL更新がバックアップに含まれる。 |
| `CreateBackup_MissingSourceFailsWithoutCreatingDatabaseOrBackup` | 元DBがない場合、DBやバックアップを新規作成しない。 |
| `CreateBackup_InvalidSourceFailsWithoutLeavingBackupOrRemovingExistingFiles` | 空／破損DBで失敗し、既存バックアップと既存一時ファイルを保持する。 |
| `CreateBackup_UnwritableDestinationFailsWithoutChangingSource` | 保存先をディレクトリにできない場合に失敗し、元DBを保持する。 |

### メモリ・表示・構成

#### `MemoryLimitPolicyTests`

| テスト | 目的・確認内容 |
|---|---|
| `GetAutomaticLimitBytes_UsesTenPercentByDefault` / `GetAutomaticLimitBytes_AllowsAtMostEightyPercent` | 既定10%と80%の計算を確認する。 |
| `GetAutomaticLimitBytes_ReturnsNullWhenInstalledMemoryIsUnavailable` / `GetAutomaticLimitBytes_RejectsPercentagesOutsideTheAllowedRange` | 搭載量null・0・負数を取得不能として扱い、0・81%を拒否する。 |
| `ValidateManualLimitBytes_RejectsNonPositiveValues` / `ValidateManualLimitBytes_RejectsNonPositiveLimitsForBothOverloads` | 手動上限の0・負数を拒否する。 |
| `CreateScanLimits_UsesBudgetTiers` | 1バイト、256MiB・512MiB・1GiBの直前と境界、`long.MaxValue`で並列数、バッファ、バッチを確認する。 |
| `CreateScanLimits_CapsEachConcurrencyByProcessorCount` | CPU数に応じて並列数を制限する。 |
| `CreateScanLimits_RejectsNonPositiveBudgets` / `CreateScanLimits_RejectsNonPositiveProcessorCounts` | 予算・CPU数の非正値と対象引数名を確認する。 |
| `ScanResourceLimits_RejectsOutOfRangeValues` | 並列数、バッファ、バッチの範囲外を拒否する。 |
| `ValidateManualLimitBytes_WithoutInstalledMemoryAcceptsAnyPositiveLimit` / `ValidateManualLimitBytes_RejectsNonPositiveKnownInstalledMemory` | 搭載量不明時の正値を受け付け、既知量の非正値を拒否する。 |
| `ValidateManualLimitBytes_AcceptsRoundedInclusiveBoundaries` / `ValidateManualLimitBytes_RejectsOutsideRoundedBoundaries` | 既知搭載量の1～80%に対応する代表的な丸め後の内外境界と`long.MaxValue`近辺を確認する。すべての搭載量は網羅しない。 |
| `GetAutomaticLimitBytes_HandlesLongMaxValueWithoutOverflow` | `long.MaxValue`に対する1%・80%計算のオーバーフローを防ぐ。 |

#### `AnalysisMemoryWatchdogTests` / `PhysicalMemoryProviderTests`

| テスト | 目的・確認内容 |
|---|---|
| `BudgetAndAvailableMemoryAreCheckedAtExactBoundaries` | 専有メモリが目標直前では継続、到達時はキャンセルする。 |
| `LowAvailableMemoryCancelsOperation` | 空き物理メモリ不足で中止理由を設定してキャンセルする。 |
| `FailedMonitoringCancelsInsteadOfContinuingUnchecked` | Win32読み取りエラーを通知対象にし、監視なしで続行しない。 |
| `MonitorCancelsOnLaterMemoryGrowth` | タイマーによる後続の使用量増加を検知し、操作をキャンセルする。 |
| `ExistingCancellationDoesNotCreateAMemoryFailure` | 既にキャンセルされた操作は、追加の監視失敗を作らない。 |
| `GetCurrentSnapshot_ReportsProcessAndAvailableMemoryOnWindows` | Windowsでは実プロセスと利用可能メモリの値を確認し、他OSでは未対応例外を確認する。 |

監視テストは主に注入した値で判定を検証する。ネイティブ処理中の瞬間的な超過を完全に防ぐことや、GPUメモリを含む厳密な上限は保証しない。

#### `ThumbnailLoadTests` / `ApplicationIconConfigurationTests`

| テスト | 目的・確認内容 |
|---|---|
| `CancelBeforeStart_PreventsLoad` / `CancelWhileRunning_NotifiesTheLoadAndAllowsCleanup` | 開始前のキャンセルで処理せず、実行中にはキャンセルトークンを通知する。 |
| `RepeatedStart_OnlyRunsOnce` | 同じロードは複数回開始しても1回しか実行しない。 |
| `CancelWhileWaiting_CancelsPendingWork` | 待機中の処理にキャンセルを伝播する。 |
| `FailedLoad_CleansUpAndCannotRestart` | 失敗を伝播し、同じロードを再開始しない。 |
| `ApplicationIcon_IsWhitespaceFreeAndPointsToExistingIcon` | プロジェクトのアイコン値に余分な改行がなく、ICOファイルが存在し、基本ヘッダーに画像があることを確認する。EXEの全表示環境までは確認しない。 |

#### `TargetFrameworkConfigurationTests`

| テスト | 目的・確認内容 |
|---|---|
| `ProjectTargetsNetEleven` | アプリ、Core、Infrastructure、テストのプロジェクトファイルが.NET 11を対象とする。 |
| `GlobalJsonPinsNetElevenSdk` | `global.json`で指定したSDKのメジャーバージョンが11である。 |
| `DotnetWorkflowsInstallSdkFromGlobalJson` | CI・CodeQL・発行のSDKセットアップが`global.json`を参照する。 |
| `PublishWorkflowUsesTheAppsNetElevenTarget` | 発行workflowにアプリの.NET 11ターゲットが指定されている。 |

### テスト環境・UI・性能

#### `CacheUiTestGuardTests`

| テスト | 目的・確認内容 |
|---|---|
| `GetRoot_RejectsMissingOrInvalidLaunchIdentifier` | 起動IDの欠落・不正とマーカー欠落を拒否する。 |
| `GetRoot_RequiresMatchingMarkerAndOwnedTemporaryDirectory` | 一致するID・マーカー・専用ディレクトリを要求し、ID重複・不一致や不正ルートを拒否する。 |

#### `CacheUiSmokeTests` / `CacheUiTestFixture.cs`

| テスト | 目的・確認内容 |
|---|---|
| `ChangedContentWithSameSizeAndTimestamp_RebuildsCache` | テスト専用アプリを起動し、ウィンドウ縮小時のオプション内スクロール、入力欄とスクロールバーの非重複、キャッシュ消去・メモリ設定・自動選択設定、実DB更新とpHash再生成を確認する。不正なpHashをDBに設定し、完全一致と類似の両スキャンが警告後にキャッシュなしで再試行し、不正な記録を保持することも検証する。完全一致後の類似解析時および結果描画直後のキャンセル・例外で、未確定の結果を破棄し、選択・整理を拒否して古いキャッシュ記録を保持することを確認する。正常完了後は結果を選択でき、一時ディレクトリ内への移動後も残存グループを再選択できる。消去・解析の失敗やメモリ超過はテスト用に注入する。実バックアップDBの保持は`SqliteAnalysisBackupServiceTests`で確認する。 |

実際のWinUIコントロールとWindows画像デコーダーを使う一方、スキャン等は内部ハンドラーを直接呼び、設定・メモリ値や中断・失敗も一部注入する。少数の合成BMPを使い、外部ツールによる完全なユーザー操作、大規模画像、ごみ箱操作は確認しない。

#### `ScanPerformanceTests`

| テスト | 目的・確認内容 |
|---|---|
| `SyntheticDuplicateScan_ReportsTimeAndProcessMemoryForBudgetTiers` | 合成ファイル5,000件で予算別の完全一致結果と件数を照合し、初回／再実行のCPU pHash解析でデコード再利用を確認する。時間、専有コミット量、ワーキングセットを出力するが、性能閾値で合否判定しない。 |

## 5. カバーしていない主な範囲

- ユーザー視点の外部操作だけによるE2E、フォルダーピッカー・実際のごみ箱への移動、通常表示での大規模スクロール・全カード操作。
- 多様な実画像、破損形式、巨大画像、全Windowsバージョン・ディスプレイ・GPU・ドライバーでの互換性や誤検出率。
- 実画像・OpenCV・CUDAを含む大規模メモリピークの保証。現在のメモリ値は監視対象プロセスの目標であり、瞬間的超過を防ぐ厳密な上限ではない。
- CI設定の存在だけでのActions成功、カバレッジ率だけでの安全性・仕様網羅性の保証。

新たなバグや仕様を実装するときは、関連するテストファイルに再現・境界・失敗時の確認を追加し、このカタログと実行条件も更新する。必要な場合は、分離可能な一時データを使った統合・実アプリ試験を追加する。

## 6. テストを追加するときの方針

- まず仕様と呼び出し側から見える結果を決め、正常系だけでなく境界、不正入力、キャンセル、I/O失敗と後片付けを必要に応じて追加する。テスト名に対象・条件・期待する結果を含める。
- 現在の`WinImageDupDelete.Tests`は単一プロジェクト内に機能別ファイルを置く構成である。ファイル数が増えた場合は、このプロジェクト内に`Analysis`、`Configuration`、`Infrastructure`等のサブフォルダーを設けて整理できるが、現在それらのサブフォルダーは存在しない。既存のテストプロジェクトとソリューションでの検出を維持する。
- 入力は可能な限りテスト内で生成し、各実行で独立した一時フォルダーを使う。固定画像等を追加する場合は製品の`src`ではなく`tests`側に置き、必要なコピー設定とライセンスを明示する。実ユーザーデータ、通常の分析DB、既存バックアップをテストの入力や削除対象にしない。
- 実アプリUI試験は、既存の隔離ガード、明示的な起動と所有確認、失敗時の安全な終了・後片付けを維持する。テスト用設定を通常の利用者設定に保存しない。時間待ちだけに頼らず、状態を確認してタイムアウトを設ける。
- 将来、外部操作のみのE2Eを追加する場合は、UI Automationを利用するドライバーやAppium等から実行し、安定した`AutomationId`、隔離されたデータ・DB、選択後の実ファイル状態を確認する。そのテストは現在未実装であり、実際の削除・ごみ箱操作を含める場合は特に試験対象と後片付けを明示する。
- 実行環境、スキップ条件、使用する実装／テストダブル、確認しない範囲をカタログに記録する。性能試験は入力・実行順・キャッシュ・計測対象を記し、結果の数値を環境に依存しない保証として扱わない。
