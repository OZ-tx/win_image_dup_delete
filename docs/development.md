# 開発環境とデバッグ

## Visual StudioでWinUI/MSIXアプリをデバッグする

1. `WinImageDupDelete.slnx`を**ソリューションとして**開く（フォルダーを開くのではない）。
2. ソリューション エクスプローラーで`WinImageDupDelete.App`プロジェクトをスタートアップ プロジェクトに設定する。
3. 起動プロファイルに`WinImageDupDelete.App (Package)`を選ぶ。MSIXパッケージとして配置してデバッグするプロファイルである。`(Unpackaged)`は異なる起動方式であり、MSIXデバッグの代わりにはならない。
4. Configuration Managerで構成を`Debug`、プラットフォームを実行環境に合わせて選ぶ（通常はx64）。アプリプロジェクトの**Build**と**Deploy**を有効にする。
5. ソリューションを再読み込みしてからF5で起動する。ソリューションやプロジェクトの構成を変更した後は、Visual Studioを再読み込みして古い構成キャッシュを使わないようにする。

このリポジトリでは、`WinImageDupDelete.slnx`のアプリプロジェクトに`<Deploy />`を指定している。MSIXデバッグに必要な配置対象指定である。アプリプロジェクトは`AnyCPU`、`x86`、`x64`、`ARM64`のプラットフォームと、`win-x86`、`win-x64`、`win-arm64`のRuntime Identifier（RID）を定義している。ソリューション構成、プロジェクトの`Platforms`、Configuration ManagerのBuild/Deploy設定を変更するときは、互いに整合していることを確認する。

## よくあるエラー

### `The project needs to be deployed before we can debug`

MSIXデバッグに必要な配置が構成されていない。Configuration Managerでアプリプロジェクトの**Deploy**を有効にし、ソリューション内のアプリプロジェクトに`<Deploy />`があることを確認する。設定変更後はソリューションを再読み込みする。

### `NETSDK1047`（assetsに`net10.0-windows.../win-x64`などのターゲットがない）

ビルドで要求されたRIDがNuGet復元の資産ファイルに含まれていない。アプリの`.csproj`に使用するRIDが`RuntimeIdentifiers`として宣言されているか確認し、復元してから再ビルドする。

```powershell
dotnet restore src\WinImageDupDelete.App\WinImageDupDelete.App.csproj
dotnet build WinImageDupDelete.slnx --configuration Debug
```

### ソリューションとプロジェクトの構成が一致しない

Visual Studioが報告する有効な構成（例：`Debug|x86`、`Debug|x64`、`Debug|ARM64`）と、Configuration Managerでアプリに割り当てた構成を照合する。`Any CPU`を使う場合は、アプリプロジェクトの`Platforms`にも`AnyCPU`が含まれている必要がある。プラットフォームを追加・削除した場合は、ソリューション構成、プロジェクト設定、RID一覧を一緒に更新し、ソリューションを再読み込みして確認する。
