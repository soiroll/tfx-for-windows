

**主な違いは、通常ビルドが開発・実行用、`build-release.ps1` が配布用の単体 exe を作ること。** アプリの機能が変わるというより、出力形式と実行に必要なものが違う。

この文書は、通常ビルド、`win-x64` 指定ビルド、`scripts/build-release.ps1` の出力差と、別の PC へ移すときの要件をまとめる。

## ビルド出力の違い

通常の Release ビルド（例：`dotnet build -c Release`）

| 出力                                                            | 形式                                                                         | 実行時の .NET 要件                        | CPU / ネイティブ依存                                                           |
| ------------------------------------------------------------- | -------------------------------------------------------------------------- | ----------------------------------- | ----------------------------------------------------------------------- |
| `bin/Release/net10.0-windows10.0.19041.0/`                    | `Tfx.exe`、`Tfx.dll`、依存 DLL、`.deps.json`、`.runtimeconfig.json`、PDB などを別々に配置 | .NET 10 Windows Desktop Runtime が必要 | 今回確認した `Tfx.exe` は x64。依存情報には WebView2 Loader の x86 / x64 / ARM64 が含まれる |
| `bin/Release/net10.0-windows10.0.19041.0/win-x64/`            | アプリ DLL や依存 DLL を別々に配置。PDB もある                                             | .NET 10 Windows Desktop Runtime が必要 | x64 向け。依存情報は `win-x64` を対象にする                                           |
| `artifacts/release/tfx-for-windows-<version>-win-x64/Tfx.exe` | `build-release.ps1` が作る圧縮済み単一ファイル                                          | 既定では .NET ランタイムを exe に含む            | `win-x64` 専用                                                            |

`bin` の2種類はどちらも単一 exe ではない。今回の出力では、両方の `Tfx.runtimeconfig.json` が `Microsoft.NETCore.App` と `Microsoft.WindowsDesktop.App` の 10.0.0 を要求している。そのため、`win-x64` フォルダーにあるからといって自己完結型とは限らない。

RID なしの `bin/Release/net10.0-windows10.0.19041.0/` 出力では、`Tfx.deps.json` が WebView2 Loader の複数アーキテクチャ用アセットを列挙する。`win-x64` 出力では x64 用を選ぶ。今回の実ファイルでは両方の `Tfx.exe` が x64 形式だった。

- リリーススクリプトは `dotnet publish` に `-r win-x64`、既定で自己完結型、`PublishSingleFile=true`、圧縮、ネイティブライブラリの exe 内包を指定する。
- シンボルも出力しない設定。最後に出力フォルダー内が `Tfx.exe` だけか、バージョンが `Tfx.csproj` と一致するかを確認する。（別文書から）
- PDB を出力せず、publish 先に `Tfx.exe` 以外が残ると失敗する。`-FrameworkDependent` を指定すると .NET ランタイムを含めない単一ファイル発行に切り替わる。[`build-release.ps1`](../scripts/build-release.ps1)

スクリプトは同じバージョン・ランタイム用の publish フォルダーだけを削除して作り直す。`artifacts/release` 全体や他バージョンの出力は削除しない。英語 README には「既存ファイルを上書きする」とあるが、実装は対象フォルダーを削除してから発行する。

同じソースと版から作った場合、これらの出力のアプリ機能は基本的に同じ。違いは主に配布形式、ランタイムの同梱、RID ごとのネイティブ依存物である。WebView2 Runtime はどの形式でも別途必要。[ビルド手順](../README.ja.md#ビルド)

- scripts/build-release.ps1
**DLL が見えないだけで、必要な中身は exe に入っている。** `Tfx.dll`、参照 DLL、`.deps.json`・`.runtimeconfig.json` などは単一ファイルにまとめられる。ネイティブライブラリも exe に含まれ、起動時に展開される設定だ。PDB がない影響はデバッグ情報が減ることだけで、通常の実行機能には関係しない。

**メモリ使用量は差が出る可能性がある。** このスクリプトは exe を小さくするため `EnableCompressionInSingleFile=true` にしている。圧縮されたアセンブリは起動時にメモリ上へ展開されるため、通常の DLL 形式より起動が遅くなったり、プロセスのメモリ使用量が増えたりする場合がある。どれだけ差が出るかはアプリの実行状況次第で、この場では未測定。PDB の有無は、通常の実行時メモリにはほぼ関係しない。[圧縮とメモリ使用量の説明](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview#compress-assemblies-in-single-file-apps)

## ポータブル ZIP

`scripts/build-zip.ps1` はビルドを行わない。`build-release.ps1` が作った `Tfx.exe` を、利用可能な `LICENSE`、`NOTICE`、README 類と一緒に ZIP へ格納する。`config.toml` と `settings.json` は ZIP に含めない。

設定とセッション状態を別の PC へ移すには、`config.toml` と `settings.json` を `Tfx.exe` の隣へコピーする。`config.toml` がなければ起動時に作られ、`settings.json` にはウィンドウ位置や前回の状態などが保存される。設定に外部パスや `{scripts}` を使う場合は、参照先も移すか、新しい PC に合わせて変更する。[設定ガイド](configuration.ja.md)

## 別の PC で使う場合

- `bin/.../win-x64/` を使う場合は、フォルダー全体をコピーする。コピー先に .NET 10 Windows Desktop Runtime x64 と WebView2 Runtime が必要。
- 自己完結型のリリース ZIP を使う場合、別途 .NET 10 Runtime は不要。WebView2 Runtime は必要。
- WebView2 のユーザーデータと PDF キャッシュは `%LOCALAPPDATA%\tfx\` 以下に作られる。Git やユーザー定義コマンドの永続承認も `%LOCALAPPDATA%\Tfx\` 以下に保存されるため、設定ファイル2つだけでは引き継がれない。永続承認を移すかどうかは、別 PC で改めて判断する。
- `config.toml` に書いたパスや `{scripts}` の内容、外部ツールもコピー先で使える状態にする。Git・コマンドの永続承認や WebView2 のデータは別の `%LOCALAPPDATA%` にあるため、この2ファイルをコピーしても引き継がれない。承認はコピー先で再度行うことになる。


## レジストリと保存データ

ソースを検索した範囲では、アプリ自身が Windows レジストリに直接書き込む処理、スタートアップ登録、アンインストール情報の登録は見つからなかった。通常ビルドやポータブル版を直接起動しても、インストーラーとして登録する処理はない。

ただし、ポータブル版もデータを一切残さないわけではない。`config.toml` と `settings.json` は exe と同じフォルダーに保存される。WebView2 データや PDF キャッシュ、一部の永続承認は `%LOCALAPPDATA%` に保存される。また、Windows の Prefetch など OS 側の実行関連記録は、ポータブル版であることだけでは防げない。[Microsoft Learn: App Launch Prefetch](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ns-processthreadsapi-override_prefetch_parameter)

## 確認範囲

スクリプトと設定、今回の `bin/Release` 出力ファイルを読み取って整理した。ビルドスクリプト、アプリ、別 PC での動作は実行していない。
