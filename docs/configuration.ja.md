# tfx for Windows 設定

[English](configuration.md) | 日本語

tfx for Windows は `config.toml` と `settings.json` を `Tfx.exe` と同じフォルダーに保存します。保存先には書き込み権限が必要です。

メインのユーザー編集設定ファイルは `config.toml` です。存在しない場合は起動時に作成されます。既存ファイルは上書きしません。

ウィンドウ位置、最後に開いたパス、ピン留めフォルダー、列設定、表示モードなどのセッション状態は、`settings.json` に自動保存されます。手で編集する設定は `config.toml`、アプリが保存する状態は `settings.json` という扱いです。

旧版の設定を引き継ぐには、tfx を終了してから `%APPDATA%\tfx\` の `config.toml` と `settings.json` を新しい `Tfx.exe` と同じフォルダーにコピーしてください。`{scripts}` を使っている場合は `scripts` フォルダーもコピーしてください。

## アプリデータの保存先

exe と同じフォルダーに `data` フォルダーを作成し、生成データを保存します。各保存先は必要になった時点で選択され、exe 側のフォルダーを作成できない場合や書き込めない場合は、従来のユーザー別 AppData に保存します。

| データ | 優先保存先（`Tfx.exe` の隣） | フォールバック先 |
| --- | --- | --- |
| PDF プレビュー画像キャッシュ（最大200件） | `data/pdf-cache/` | `%LOCALAPPDATA%\tfx\pdf-cache` |
| クラッシュログ | `data/logs/crash.log` | `%APPDATA%\tfx\crash.log` |
| 移動・名前変更履歴 | `data/logs/file-moves.jsonl` | `%LOCALAPPDATA%\tfx\logs\file-moves.jsonl` |

従来の AppData は自動移行・削除せず、exe 側のキャッシュは必要に応じて新規作成します。Git とユーザー定義コマンドの永続承認は `%LOCALAPPDATA%\Tfx` 以下のユーザー専用ストアに保存します。内蔵ターミナルが信頼するブラウザー状態を保護するため、内蔵ターミナルと HTML/Markdown プレビュー共通の WebView2 ユーザーデータは `%LOCALAPPDATA%\tfx\WebView2` に保存します。

ポータブル利用には、書き込み可能な自分専用のローカルフォルダーを使用してください。生成データには PDF プレビュー画像やクラッシュの詳細などが含まれ、容量が増えたり、インストール先のコピーやバックアップに含まれたりします。フォルダーにアクセスできる他のユーザーもデータを参照・変更できる可能性があります。他者へ配布するときは生成データを含めないでください。データをコピー・削除する場合は tfx を終了してください。PDF キャッシュは削除後に再生成されます。再ビルドで出力フォルダーが作り直されることがあるため、ポータブル版はビルド出力先とは別のフォルダーで使用してください。

## 編集と自動リロード

タイトルバーの歯車ボタンで設定メニュー（「**設定ファイルを編集...**」「**エディター設定...**」「**ターミナル設定...**」）が開きます。同じ項目はファイルペインの右クリックメニューにもあります。「**設定ファイルを編集...**」または `editConfig` ショートカット（既定 `Ctrl+,`）で `config.toml` がエディターで開きます。エディターは次の順で選ばれます。

1. 「**エディター設定...**」で指定したコマンド（`settings.json` に保存。引数の `{path}` は設定ファイルのパスに展開、環境変数も展開）
2. OS の `.toml` 関連付け
3. メモ帳

tfx は `config.toml` を監視しており、保存すると即座に再適用されます — 再起動は不要です。ショートカット（ツールバーのツールチップ含む）、`[colors]` / `[opacity]`、`[font]`、`[layout]`、`[openWith]`、`[[commands]]`、内蔵ターミナルの配色・フォントはすぐに反映されます。設定にエラーがある場合（起動時・リロード時とも）はエラー一覧をダイアログとステータスバーに表示します。各エラーには `config.toml` の行番号が付きます（例: `line 12: Invalid color for ...`）。アプリは動作を続け、不正な値は直前の設定または既定値にフォールバックします。

即時反映されないもの:

- `[startup]` — 起動時にのみ読み込まれ、次回起動時に反映されます。
- `[terminal] shell` と背景透過（`[terminal] background` の追加/削除）— ターミナルペインを開き直したときに反映されます。

## 現在の対応範囲

`config.toml` は次の項目に対応しています。

- トップレベルの `version = 1`
- `[font]`
- `[colors]`
- `[opacity]`
- `[layout]`
- `[startup]`
- `[shortcuts]`
- `[terminal]`
- `[openWith]`
- `[fileHistory]`
- `[vim]`
- `[preview]`
- `[permissions]`

TOML は小さなサブセットだけを受け付けます。

- `[section]` 形式のテーブル
- `key = value` 形式の代入
- ダブルクォート文字列
- `leftFolders` / `rightFolders` など起動時フォルダー / タブ一覧用の文字列配列
- 数値のフォントサイズ、透明度、ペインの枠線の太さ
- `"#RRGGBB"` 形式のカラー
- クォート外の `#` コメント

未対応セクションと未対応キーは無視されます。不正な値はクラッシュさせず、組み込み既定値にフォールバックしてステータス警告を表示します。

## 既定ファイル

新規環境では、Windows 版として自然なショートカット表記のファイルを作成します。

```toml
version = 1

[font]
ui = "system"
mono = "monospace"
size = 13

[layout]
paneBorderThickness = 2

[fileHistory]
enabled = true
maxEntries = 100

[vim]
enabled = true

[permissions]
windowsAcl = true
showDetails = false

[preview]
fields = ["name", "kind", "size", "dimensions", "location", "created", "modified", "access", "owner", "encoding", "newline"]
hideMetadataWhenRendered = false

[shortcuts]
reload = "f5"
openTerminal = "ctrl+shift+t"
togglePreview = "ctrl+shift+p"
toggleFolderTree = "ctrl+b"
collapseFolders = "ctrl+shift+b"
toggleSplit = "ctrl+backslash"
toggleHorizontalSplit = "ctrl+shift+backslash"
swapPanes = "ctrl+shift+x"
focusSearch = "ctrl+f"
focusFilePane = "ctrl+1"
focusTerminal = "ctrl+2"
toggleHidden = "ctrl+shift+."
goBack = "alt+left"
goForward = "alt+right"
goUp = "alt+up"
openItem = "enter"
newFolder = "ctrl+shift+n"
newFile = "ctrl+n"
rename = "f2"
moveToTrash = "delete"
compressToZip = "ctrl+k"
extractZip = "ctrl+shift+e"
copyItems = "ctrl+c"
cutItems = "ctrl+x"
pasteItems = "ctrl+v"
pasteAsText = "ctrl+shift+v"
selectAll = "ctrl+a"
undoFileOperation = "ctrl+z"
redoFileOperation = "ctrl+y"

# [startup]
# layout = "single"
# preview = "restore"
# terminal = "restore"
# folderTree = "restore"
# rightFolder = "~/Downloads"
# rightFolders = ["~/Downloads", "~/Documents"]

# [terminal]
# app = "wt.exe"
# arguments = "-d {path}"

# [openWith]
# md = "code"
# pdf = "C:\\Program Files\\SumatraPDF\\SumatraPDF.exe"
```

## キー

### `version`

必須のトップレベル整数です。

```toml
version = 1
```

対応している値は `1` のみです。

### `[font]`

アプリ全体のフォントファミリーと基準サイズを設定します。

```toml
[font]
ui = "system"
mono = "monospace"
size = 13
# 任意のペイン別オーバーライド（ファミリーおよび/またはサイズ。グローバル mono を上書き）:
# fileList = "monospace"
# fileListSize = 12
# preview = "monospace"
# previewSize = 12
# terminal = "monospace"
# terminalSize = 12
# folderTree = "monospace"
# folderTreeSize = 12
```

| キー | 型 | 既定値 | 説明 |
| --- | --- | --- | --- |
| `ui` | string | `"system"` | ツールバー、ヘッダー、ダイアログ風 UI などの UI フォント。 |
| `mono` | string | `"monospace"` | ファイル一覧・フォルダーツリー・プレビューの等幅フォント。下のペイン別キーで上書き。 |
| `size` | number | `13` | 基準フォントサイズ。範囲は `8` から `40` です。 |
| `fileList` / `fileListSize` | string / number | (mono / `size`) | ファイル一覧ペインのフォント / サイズ。 |
| `preview` / `previewSize` | string / number | (mono / `size`) | テキスト / CSV プレビューのフォント / サイズ。 |
| `terminal` / `terminalSize` | string / number | (mono / ペインサイズ) | 内蔵ターミナルペインのフォント / サイズ。`[terminal] font` / `fontSize` が指定されていればそちらが優先。 |
| `folderTree` / `folderTreeSize` | string / number | (mono / `size`) | フォルダーツリーのフォント / サイズ。 |

Windows では `"system"` は `Segoe UI, Yu Gothic UI, Meiryo`、`"monospace"` は `Cascadia Mono, Consolas, Yu Gothic UI` に対応します。それ以外の文字列は WPF のフォントファミリー名として扱います。

### `[colors]`

セマンティックカラーを上書きします。値は `"#RRGGBB"` 形式です。

```toml
[colors]
fileListBackground = "#000301"
fileForeground = "#CFFFCF"
directoryForeground = "#6FFF80"
```

現在の Windows 版で主に反映されるキー:

| キー | 現在の反映先 |
| --- | --- |
| `fileListBackground` | メインパネル / 一覧背景。 |
| `headerBackground` | 上部ツールバー、ステータスバー、アプリ背景のフォールバック。 |
| `inputBackground` | パス欄、テキストボックス、スクロールトラック、テキスト / CSV preview 背景。 |
| `fileListRowAlternate` | ファイル一覧と CSV preview の交互行。 |
| `fileListRowHovered` | ツールバー、メニュー、ツリーなどの hover 背景。 |
| `fileListRowDropTarget` | `fileListRowHovered` 省略時の hover フォールバック。 |
| `fileListRowSelected` | 選択行、選択アイコン、選択済み toggle、アクティブペイン背景のフォールバック。 |
| `fileListRowSelectedForeground` | 選択行と選択アイコンの文字色。省略時は選択背景から黒 / 白を自動選択します。 |
| `fileForeground` | 主要テキスト。 |
| `directoryForeground` | アクセント色のフォールバック。 |
| `secondaryForeground` | 補助テキスト。 |
| `headerForeground` | 補助テキストのフォールバック。 |
| `titleBarBackgroundActive` | アクティブファイルペイン背景。 |
| `titleBarBackgroundInactive` | 非アクティブファイルペイン背景。 |
| `paneBorderInactive` | 通常の境界線。 |
| `paneBorderActive` | フォーカス境界線のフォールバック。 |
| `paneBorderKeyboardTarget` | フォーカス境界線。 |
| `splitHandleActive` | アクセント色のフォールバック。 |
| `folderTreeSelectedInactive` | 非アクティブなツリー選択背景。 |
| `disabledForeground` | 無効状態のメニュー / コントロール文字色。 |
| `scrollbarThumb` | スクロールバーのつまみ。 |
| `scrollbarThumbHovered` | hover 中のスクロールバーつまみ。 |
| `scrollbarThumbDragging` | ドラッグ中のスクロールバーつまみ。 |

macOS 版 tfx の他のカラーキーもパーサーは受け付けますが、専用 WPF 要素への接続はまだ一部未実装です。

### `[opacity]`

値は `0` から `1` の数値です。

```toml
[opacity]
background = 0.92
inactivePane = 0.5
disabledItem = 0.45
```

| キー | Windows 版での動作 |
| --- | --- |
| `background` | 透明 WPF ウィンドウ面に反映され、アプリ背景越しに背後の内容が見えるようになります。 |
| `inactivePane` | 非アクティブなファイルペイン面に反映されます。省略時は `background` を使います。 |
| `floating` | フローティング面(コンテキストメニュー、列選択ポップアップ)に反映されます。省略時は `max(background, 0.94)` を使い、半透明テーマでもメニューが読みやすい濃さを保ちます。 |
| `disabledItem` | tfx 互換のため受け付けます。WPF の無効状態の透明度は、現時点ではアプリ側スタイルの値を使います。 |

ファイル一覧に重なる Space のクイックプレビュー枠は、`background` に関わらず常に不透明で描画し、下の一覧が透けて読みにくくならないようにします。

`background = 0.0` の場合でも、カスタムタイトル / ドラッグ領域と右端リサイズ領域にはほぼ見えないヒットテスト面を残すため、ウィンドウ移動と幅変更は可能です。

### `[layout]`

```toml
[layout]
paneBorderThickness = 2
```

`paneBorderThickness` は、ペインの枠線と共有境界線の太さをデバイス非依存ピクセルで指定します。指定可能な数値は `1` から `8` で、既定値は `2` です。アクティブなファイルペインの枠には `[colors]` のフォーカス境界色（`paneBorderKeyboardTarget` または `paneBorderActive`）を使用します。共有境界線は1本で、ドラッグ範囲は8デバイス非依存ピクセル以上を確保します。ファイルの保存時に反映されます。

### `[startup]`

起動時のペイン構成を設定します。

```toml
[startup]
layout = "split"
preview = "show"
leftFolders = ["~/source", "~/Downloads"]
leftActiveTab = 0
rightFolders = ["~/Documents", "~/Desktop"]
rightActiveTab = 0
```

| 値 | 動作 |
| --- | --- |
| `"single"` | 1 ペインで起動します。 |
| `"split"` | 2 ペインで起動します。 |
| `"restore"` | `settings.json` の保存済み single / split 状態を使います。 |

`preview` は起動時の preview pane を設定します。

| 値 | 動作 |
| --- | --- |
| `"show"` | preview pane を表示して起動します。 |
| `"hide"` | preview pane を非表示で起動します。 |
| `"restore"` | `settings.json` の保存済み preview pane 状態を使います。 |

`terminal` は内蔵ターミナルペインの起動時状態を `"show"` / `"hide"` / `"restore"` で指定します。コマンドラインの `-t` / `-T` が優先されます。

`folderTree` は左サイドバー（ピン留め＋フォルダーツリー）の起動時状態を `"show"` / `"hide"` / `"restore"` で指定します。

表示される各ファイルペインは `settings.json` から前回のフォルダー、タブの順序、選択中のタブを復元します。戻る・進む履歴と選択ファイルはセッション内だけで保持します。`config.toml` にフォルダー一覧を明示した場合は、対応するペインの保存済みタブより優先します。左ペインではコマンドラインのフォルダー指定や有効な起動時カレントディレクトリがさらに優先されます。

利用できないフォルダーは除外します。選択中だったタブが利用できない場合は、元の順序で最も近い残存タブを選択します（同じ距離なら前のタブ）。有効なタブが残らない場合は、利用可能なら保存済みのペインパスを、そうでなければ通常の既定フォルダーを開きます。

`leftFolder` / `rightFolder` は起動時タブを 1 つ指定します。

```toml
[startup]
layout = "split"
leftFolder = "~/source"
rightFolder = "~/Downloads"
```

`leftFolders` / `rightFolders` は複数の起動時タブを指定します。存在しないフォルダーはスキップされます。`leftActiveTab` / `rightActiveTab` は指定した一覧の 0 始まりのアクティブタブ番号です。省略時は 0、範囲外は一覧の範囲内に補正します。選択したタブが利用できない場合は、同じ規則で最も近い残存タブを使います。

```toml
[startup]
layout = "split"
leftFolders = ["~/source", "~/Downloads"]
leftActiveTab = 1
rightFolders = ["~/Documents", "~/Desktop"]
rightActiveTab = 0
```

`leftTabs` / `rightTabs` は `leftFolders` / `rightFolders` の別名として受け付けます。

パスには絶対パス、`%USERPROFILE%\Downloads` のような環境変数付きパス、`~` 付きユーザーパスを指定できます。

`geometry` は起動時のウィンドウサイズ/位置を X11 形式 `[幅x高さ][+X+Y]` で指定します（DIP、オフセット先頭の `-` は右端/下端基準）。指定すると最大化を解除して配置します。コマンドラインの `-g` / `--geometry` が優先されます。

```toml
[startup]
geometry = "1200x800+100+50"
```

### `[git]`

既定では Git を自動起動しません。リポジトリを開き、ファイル一覧の右クリックメニューの「Git 状態表示」から承認方法を選択します。

- **今回の起動中のみ Git 状態表示を許可** — 承認はメモリ上だけに保持し、tfx の終了時に破棄します。
- **Git 状態表示の許可を保存** — 現在の Windows ユーザー専用の `%LOCALAPPDATA%\Tfx\GitTrust` に承認を保存します。リポジトリごとに `<SHA256(リポジトリルート)>.trust` ファイルを作成し、その中に承認指紋を記録します。
- **Git 状態表示の許可を取り消す** — 保存した承認を含めて取り消します。

同じリポジトリで別の承認方法を選ぶと切り替えられます。旧 `[git] trustedRoots` は互換性のため読み飛ばし、承認として使用しません。

Windows の承認は作業ツリーと Git ディレクトリ、設定ファイルの Windows ファイル ID、設定内容の SHA-256、および実行する `git.exe` の絶対パスと SHA-256 に結び付きます。起動前後に照合し、変更を検出した場合は承認を取り消します。ネストした別リポジトリには別途承認が必要です。パスの大文字・小文字は承認時と同じ表記を使用してください。

Windows の Git 状態表示は、安全側に制限するため、通常のローカル固定ドライブ上の `.git` ディレクトリと、許可された基本設定のみをサポートします。worktree の `.git` ファイル、junction、symlink、UNC、ネットワークドライブ、include、外部フィルター、拡張設定、曖昧な設定構文は拒否します。Git の設定自体をアプリが変更することはありません。

Windows のブランチ名は、小さな `.git/HEAD` ファイルを直接読んで表示します。この処理では Git を起動せず、リポジトリ設定も解釈しません。ファイルごとの変更状態は別経路で、リポジトリの承認後に限り、承認済みの Git for Windows を制限した環境で起動します。出力、実行時間、メモリ、子プロセス数にも上限があります。これは実行を制限する設計であり、独立したセキュリティ境界ではありません。Git は現在の Windows ユーザーと同じ権限で動くため、同一ユーザーによる変更や競合は残ります。

`\\wsl.localhost\...` および `\\wsl$\...` 経由の WSL2 リポジトリも、ブランチ名とファイルごとの変更状態を表示できます。Windows と同じ **Git 状態表示** メニューから、今回の起動中のみの承認、永続承認、取消ができます。2 種類の UNC 形式は同一のリポジトリとして扱い、Linux のパスは大文字・小文字を区別します。ディストリビューションの既定の非 root ユーザーとシステム Git を使います。Windows の `[git] executable` 設定は適用されません。

WSL のブランチ表示は固定ヘルパーで通常の HEAD メタデータを上限付きで読み取ります。ファイル状態は Linux 側のリポジトリ実体、設定、ツールの指紋を承認した後に取得します。システム Python 3、Git、ファイル記述子による bind mount と user namespace の無効化に対応した bubblewrap、libseccomp が必要です。対応するディストリビューションは x86-64 または ARM64 の glibc 環境です。読み取り専用のリポジトリ、承認済みの固定設定、名前空間隔離、システムコール制限、実行時間・出力制限を適用します。未対応の Git メタデータ、ディストリビューションのルートファイルシステム外のマウント、隔離機能を利用できない環境では実行を拒否します。パッケージは自動インストールしません。選択したディストリビューションとシステム実行環境は信頼の前提です。UNC の再帰監視には制約があるため、WSL の状態はフォルダー移動やウィンドウのアクティブ化で更新します。

bubblewrap のサンドボックスはファイル状態の取得ごとに作成されます。Git と bubblewrap の終了に伴いプロセスと名前空間が終了し、ヘルパーは最後の信頼性確認と出力の後に一時ファイル記述子を閉じて終了します。ヘルパー全体に7秒の期限があり、Windows 側の12秒監視が外側の上限になります。タイムアウトやキャンセル時はプロセスツリーの終了処理を行います。承認候補の確認とブランチ表示では bubblewrap を起動しません。この後処理は WSL ディストリビューションや VM の停止を意味しません。WSL のアイドル停止は別管理です。現行の WSL 資料では `instanceIdleTimeout` の既定値は15秒で、`.wslconfig` から変更できます。他のプロセスが実行中ならディストリビューションは停止しない場合があります。tfx は `wsl --terminate` や `wsl --shutdown` を呼びません。後者は実行中の全ディストリビューションと WSL 2 VM を停止します。[WSL の詳細設定](https://learn.microsoft.com/en-us/windows/wsl/wsl-config) と [WSL の基本コマンド](https://learn.microsoft.com/en-us/windows/wsl/basic-commands)を参照してください。

標準インストールは Program Files 配下から検出します。PortableGit を使用する場合は、実体の絶対パスを指定します。

```toml
[git]
executable = "E:/tools/PortableGit/mingw64/bin/git.exe"
```

PATH は実行ファイルの探索に使用しません。通常の PortableGit の `cmd/git.exe` が指定された場合は `mingw64/bin/git.exe` を使用します。承認の確認画面で実際の実行パスを確認してください。Git の付属 DLL や関連ファイルも信頼する必要があるため、他ユーザーから書き換え可能な場所やダウンロード直後の未確認の Git を指定しないでください。

永続承認は他ユーザーからの書き込みを ACL で制限します。同一ユーザー権限のプロセスによる承認やリポジトリの改変、および照合と起動の間の競合には制約が残ります。Git の付属 DLL 全体の指紋照合は行いません。起動中のみの承認は永続的な承認情報を残さないため、安全性優先の場合に適しています。既存の永続承認を削除できない環境では、安全側に切替を中止します。

#### WSL環境確認コマンド

「Git 状態表示を利用できません。WSL リポジトリ、Git、Python 3、bubblewrap、libseccomp、名前空間の利用可否を確認してください。」
と表示されたら

```sh
test -x /usr/bin/python3 && /usr/bin/python3 -I -S -c 'import ctypes; print("python OK")'
test -x /usr/bin/git && /usr/bin/git --version
test -x /usr/bin/bwrap && /usr/bin/bwrap --version
ldconfig -p | grep libseccomp
id -u
uname -m
```


### `[shortcuts]`

ショートカットは Windows 版の自然な修飾キー名で書きます。

```toml
[shortcuts]
reload = "f5"
goBack = "alt+left"
goForward = "alt+right"
goUp = "alt+up"
openTerminal = "ctrl+shift+t"
```

対応している修飾キー:

| トークン | 意味 |
| --- | --- |
| `ctrl`, `control` | Ctrl |
| `shift` | Shift |
| `alt` | Alt |

対応しているキー:

| トークン | 意味 |
| --- | --- |
| 1 文字の英数字 | そのキー |
| `.`, `,`, `/`, `-`, `=`, `[`, `]`, `backslash` | 記号キー |
| `up`, `down`, `left`, `right` | 矢印キー |
| `escape`, `esc` | Escape |
| `delete`, `backspace` | Delete / Backspace |
| `return`, `enter` | Enter |
| `tab` | Tab |
| `space` | Space |
| `f1` から `f24` | ファンクションキー |

主なアクションキー:

ツールバーの分割ボタンとショートカットは独立して動作します。両方オフで1ペイン、片方オンで2ペイン、両方オンで4ペインになります。分割を解除すると右列または下段のペインのタブとフォルダを破棄します。再分割時は、対応する表示中ペインと同じフォルダを開くタブを1つずつ作成します。4ペイン表示中は、どのペインでも最後のタブを閉じられません。

| キー | 既定値 | 動作 |
| --- | --- | --- |
| `reload` | `f5` | アクティブペインを再読み込み。 |
| `openTerminal` | `ctrl+shift+t` | 外部ターミナルを現在フォルダーで開く。 |
| `togglePreview` | `ctrl+shift+p` | preview pane 表示切替。 |
| `toggleFolderTree` | `ctrl+b` | フォルダーツリー（左サイドバー）表示切替。 |
| `collapseFolders` | `ctrl+shift+b` | フォルダーツリーをすべてルートまで折りたたむ。 |
| `toggleRendered` | `ctrl+shift+r` | レンダリング表示／ソース表示の切替（Markdown / HTML / CSV / JSON プレビュー）。トグルが表示されているときのみ有効。 |
| `loadExternalImages` | `ctrl+shift+i` | 現在のプレビューで画像（ローカルファイル / 外部 `https:`）を一度だけ読み込む。ボタンが表示されているときのみ有効。 |
| `toggleSplit` | `ctrl+backslash` | 垂直分割（左右）の切替。 |
| `toggleHorizontalSplit` | `ctrl+shift+backslash` | 水平分割（上下）の切替。 |
| `swapPanes` | `ctrl+shift+x` | アクティブな段の左右ペイン入れ替え。 |
| `focusSearch` | `ctrl+f` | 検索欄へフォーカス。 |
| `focusFilePane` | `ctrl+1` | アクティブなファイル一覧へフォーカス移動（ターミナルペイン内からも有効）。 |
| `focusTerminal` | `ctrl+2` | 内蔵ターミナルペインへフォーカス移動。非表示なら開いてから移動。 |
| `toggleHidden` | `ctrl+shift+.` | 隠しファイル表示切替。 |
| `goBack` | `alt+left` | 戻る。 |
| `goForward` | `alt+right` | 進む。 |
| `goUp` | `alt+up` | 親フォルダーへ移動。 |
| `openItem` | `enter` | 選択項目を開く。 |
| `newFolder` | `ctrl+shift+n` | フォルダー作成。 |
| `newFile` | `ctrl+n` | ファイル作成。 |
| `rename` | `f2` | インライン rename。 |
| `moveToTrash` | `delete` | Recycle Bin へ移動。 |
| `compressToZip` | `ctrl+k` | zip 圧縮。 |
| `extractZip` | `ctrl+shift+e` | zip 展開。 |
| `copyItems` | `ctrl+c` | Copy。 |
| `cutItems` | `ctrl+x` | Cut。 |
| `pasteItems` | `ctrl+v` | Paste（ファイル、またはクリップボードの画像/CSV/URL/リッチテキスト→`.rtf`/テキストからファイル作成）。 |
| `pasteAsText` | `ctrl+shift+v` | クリップボードのテキストを .txt ファイルとして貼り付け（リッチテキストより優先）。 |
| `selectAll` | `ctrl+a` | すべて選択。 |
| `newTab` | `ctrl+t` | アクティブペインに新しいタブを開く。 |
| `closeTab` | `ctrl+w` | アクティブタブを閉じる。 |
| `nextTab` | `ctrl+shift+]` | 次のタブへ切り替え。 |
| `prevTab` | `ctrl+shift+[` | 前のタブへ切り替え。 |
| `toggleTerminal` | `ctrl+j` | 内蔵ターミナルペインの表示切替。（既定は `` ctrl+` `` を避けています。日本語キーボードでは `` ` `` キーが「半角/全角」位置で IME に取られ届かないためです。US 配列等で問題なければ `` ctrl+` `` を指定できます。） |
| `quit` | `ctrl+q` | アプリを終了する（セッションを保存しターミナルを破棄）。ターミナルペインにフォーカスがある間はシェルの `Ctrl+Q` を優先するため無視されます。`Alt+F4` は常にウィンドウを閉じます。 |
| `editConfig` | `ctrl+,` | `config.toml` をエディターで開く（エディター設定のコマンド → OS の `.toml` 関連付け → メモ帳の順）。 |
| `showProperties` | `alt+enter` | 選択項目（未選択時は現在のフォルダー）の Windows プロパティダイアログを表示。 |
| `quickPreview` | `space` | 対応するテキストファイルを内蔵エディターで開くか、ファイルペインに重ねる読み取り専用クイックプレビューを開閉します。クイックプレビューは PageUp / PageDown でスクロール、Space・Esc・Enter・Tab や選択変更で閉じます。フォルダーは列挙した先頭5,000件を名前順に並べ、最大500件を表示します。入力欄・タイプ先頭選択の入力中は無効です。 |
| `undoFileOperation` | `ctrl+z` | 直前の取り消し可能なファイル操作を取り消す。 |
| `redoFileOperation` | `ctrl+y` | 取り消したファイル操作をやり直す。 |

`toggleTerminal` には `` ` ``（バッククォート）キー、タブ切替には `[` / `]` キーが使えます。

2 つのアクションが同じショートカットになる場合、後から来た衝突設定を無視し、ステータス警告を表示します。

### `[fileHistory]`

移動・名前変更履歴のログを制御します。`enabled = false` で新規出力を停止し、`maxEntries` は直近の操作件数（正の整数）を指定します。複数項目の一括移動は1件です。取り消し履歴は起動中のみ保持され、移動ログの有効・無効とは独立します。Undo は同一ボリューム内の安全に逆操作できる移動・名前変更に対応し、上書き・結合・競合・結果不明の操作は対象外です。

### `[vim]`

`enabled = true` でファイル一覧の Vim キーバインドを有効にします。既存のキーボードショートカットやテキスト入力、ターミナルに割り当てられた操作が優先されます。

| キー | ファイル一覧での操作 |
| --- | --- |
| `h` / `l` | 親フォルダー / 選択フォルダーを開く |
| `j` / `k` | 下 / 上の項目へ |
| `gg` / `G` | 先頭 / 末尾へ |
| `yy` / `x` / `p` | コピー / 切り取り / 貼り付け |
| `dd` / `r` / `o` | ゴミ箱へ移動 / 名前変更 / 新規作成 |
| `u` / `Ctrl+r` | ファイル操作の取り消し / やり直し |
| `gt` / `gT` | 次 / 前のタブ |
| `/` | 検索欄へ |

Space で 1 MiB 以下の編集可能な UTF-8 テキストをノーマルモードで開きます。`i` / `a` / `o` で文字入力、Esc でノーマルモードへ戻り、ノーマルモード中の Esc で閉じます。ノーマルモードでは `hjkl`、`w`、`b`、`gg`、`G`、`dd`、`yy`、`p`、`v`、`V`、`/`、`n`、`N`、`u`、`Ctrl+r` が使えます。`:w`、`:wq`、`:q`、`:q!` は保存・終了コマンドです。UTF-8 BOM と LF / CRLF を維持します。外部変更が発生したファイルは保存を中断し、未保存の変更がある場合は終了前に確認します。ノーマルモードではカーソル位置をブロック状に表示し、`/` 検索後も位置を確認できるようにします。対象外のファイルは従来の読み取り専用クイックプレビューで開きます。

### `[preview]`

`quickPreviewScope` は Space で開くプレビューとエディターの表示範囲です。`"active"` はアクティブペイン、`"all"` はファイラーペイン全体です。既定の `"auto"` はエディターをアクティブペイン、読み取り専用プレビューを全体に表示します。

`fields` は下部に固定表示するファイル情報の順序を指定する配列です。省略した項目は非表示になります。`fields = []` でファイル情報を非表示にできます。

`hideMetadataWhenRendered = true` にすると、Markdown / HTML / CSV / TSV / JSON のレンダリング表示中はファイル情報を非表示にして本文の縦方向の表示領域を広げます。状態メッセージや警告は引き続き表示されます。ソース表示に切り替えた場合やレンダリングに失敗した場合はファイル情報が再表示されます。既定値は `false` です。

JSON の整形に成功した場合、構文の色付けだけが失敗しても整形済みの内容が表示され、ファイル情報は非表示のままです。

| フィールド | 表示内容 |
| --- | --- |
| `name`, `kind`, `size`, `location` | ファイル名、種類、サイズ、場所 |
| `dimensions` | 画像の元の幅と高さ。画像寸法を取得できない場合は非表示になります。 |
| `created`, `modified` | 作成日時、更新日時（分単位） |
| `access`, `owner` | アクセス権、所有者 |
| `encoding`, `newline` | 検出されたテキストのエンコード、改行コード |

既存の設定ファイルで寸法表示を維持する場合は、`fields` 配列の任意の位置に `dimensions` を追加してください。

権限列とモード列には記号と要約を分けて表示します。プレビューの `access` は `rwx Mod` のように結合します。従来の `attributes` 設定は互換性のため受け付けます。列の表示状態と順序は名称変更後も引き継ぎます。

### `[permissions]`

`windowsAcl = true` は Windows の実行プロセスのトークンに対する ACL 判定を有効にします。完全な制御は `Full`、標準の変更権限は `Mod`、その他の基本権限は `R`、`W`、`X` の組み合わせで表示します。権限なしは `None`、基本権限を持たない特殊な権限は `Other` です。`showDetails = false` はプレビューで `Delete` や `Change ACL` などの詳細権限を追加するかを指定します。基本権限と詳細権限は同じアクセスマスクから取得するため、詳細表示の切り替えによる判定負荷の差は小さいです。ACL 判定を無効にした場合や取得不能時（Windows のリモート共有を含む）は `—` と表示します。表示は後続の操作の成功を保証するものではありません。

WSL は POSIX の記号と八進数を表示し、setuid、setgid、sticky bit にも対応します（例：`rwsr-xr-x 4755`）。Windows の ACL 設定は WSL に影響しません。WSL の権限取得では選択した信頼済みディストリビューションの `/usr/bin/stat` を既定のユーザーで起動し、シェル展開を行わず、取得時間を制限します。

種類列の `Sリンク` はシンボリックリンクの略です。ジャンクションと区別し、隠し項目は既存の表示フィルターと同じ条件で区別します。寸法列は通常のフォルダ一覧で表示中のみ画像寸法をバックグラウンドで取得し、幅×高さの画素数でソートします。取得中は現在の順序を保ち、完了後に並べ替えます。取得不能な項目は末尾に置きます。サブフォルダ検索の結果、再解析ポイント、オフラインファイル、非対応画像では一覧の寸法を取得しません。取得中は `…`、取得不能時は `—` を表示します。寸法列を非表示にすると取得を中止し、寸法でソート中なら名前順に戻します。

通常表示では画面に展開された行の寸法を読み込み、スクロールに合わせて追加取得します。寸法順ソートでは全候補を取得します。

### `[terminal]`

**外部**ターミナル（ツールバーボタン / `openTerminal` ショートカット）と、**内蔵**ターミナルペイン（`toggleTerminal`、既定 `Ctrl+J` / ツールバーのトグル）の見た目の両方を設定します。

```toml
[terminal]
app = "C:\Program Files\WezTerm\wezterm-gui.exe"
arguments = "start --cwd {path}"
```

`app` には `PATH` 上の実行ファイル、`wt.exe` / `pwsh.exe` などのアプリ実行エイリアス、絶対パスを指定できます。Windows パスは通常どおり単一のバックスラッシュで書けます。`arguments` は任意です。`{path}` はアクティブペインの現在フォルダーに置換され、安全にクォートされます。

`[terminal]` を省略した場合、tfx は `wt.exe` をアクティブペインのフォルダーで開きます。Windows Terminal が使えない場合は PowerShell にフォールバックします。`app` だけを設定して `arguments` を省略した場合も、`wt.exe`、WezTerm、PowerShell、pwsh にはフォルダーを開く既定引数を自動で補います。

#### 内蔵ターミナルの見た目

上の `app` / `arguments` は**外部**ターミナル用です。以下のキーは**内蔵**ターミナルペイン（`toggleTerminal`、既定 `Ctrl+J` / ツールバーのトグル）のスタイルを設定します:

| キー | 型 | 既定 | 説明 |
| --- | --- | --- | --- |
| `shell` | string | (自動) | 内蔵ペインで起動するシェルのコマンドライン。自動検出は PowerShell → `%ComSpec%` / cmd の順。例: `"pwsh.exe -NoLogo"`。 |
| `font` | string | (組込) | 内蔵ペインのフォントファミリー。`monospace` は `Cascadia Mono, Consolas, Yu Gothic UI` に解決。 |
| `fontSize` | number | (セッション) | フォントサイズ（`8`〜`40`）。`size` も使用可。永続値より優先。 |
| 色キー | string `#RRGGBB` | Campbell | パレット上書き（下記）。 |

`cursor` を省略するとテーマのアクセント色になります。256 色（xterm）および 24bit トゥルーカラーのエスケープシーケンスを描画します。指定できる名前付き色キー（すべて `#RRGGBB` を引用）: `background`, `foreground`, `cursor`, および 16 の ANSI スロット `black`, `red`, `green`, `yellow`, `blue`, `magenta`, `cyan`, `white`, `brightBlack`, `brightRed`, `brightGreen`, `brightYellow`, `brightBlue`, `brightMagenta`, `brightCyan`, `brightWhite`。

```toml
[terminal]
shell = "pwsh.exe -NoLogo"
font = "Cascadia Mono"
fontSize = 14
foreground = "#CCCCCC"
cursor = "#00FFA3"
brightBlack = "#5A5A5A"   # PSReadLine の履歴予測（ゴースト）テキスト
# background = "#0C0C0C"   # 省略するとウィンドウの透過に追従
```

`background` を**省略**すると、ターミナル面は透明になり tfx ウィンドウの透過設定（`[opacity] background`）に追従します。`#RRGGBB` を指定すると不透明な背景色になります。

`brightBlack` は PowerShell の PSReadLine がインライン履歴予測に使う色です。既定でやや抑えめ（`#5A5A5A`）にしてありますが、さらに暗く（例: `#3C3C3C`）すれば予測表示をより目立たなくでき、明るくすれば見やすくなります。

ファイルやフォルダーは、内蔵 PowerShell、cmd、Bash/sh の空のプロンプトへドロップします。起動時のシェルに合わせてパスが入力されます。内容を確認してから自分で実行できます。

WSL では、ディストリビューションを明示した直接起動を設定します（例: `shell = "wsl.exe -d Ubuntu-22.04 --cd /mnt/e/"`）。ディストリビューションのアカウントの既定シェルは Bash、sh、Zsh のいずれかである必要があります。`-u` / `--user` によるユーザー指定も可能です。Windows のドライブ文字付き絶対パスは WSL 自身の変換機能を使うため、独自のマウント先にも対応します。`\\wsl.localhost\Ubuntu-22.04\` または `\\wsl$\Ubuntu-22.04\` 配下のファイルやフォルダーは、ターミナルと同じディストリビューションであれば Linux の絶対パス（例: `/home/alice/file.txt`）として入力されます。その他の UNC パス、ラッパーコマンド、明示的なシェルコマンドの指定は、WSL へのパスドロップでは未対応です。

#### 内蔵ターミナルの操作

- **フォーカス** — ファイル一覧やターミナルをクリックしてキー入力先を切り替えます。Shell と Output のどちらからも `focusFilePane`（既定 `Ctrl+1`）でファイル一覧へ戻れます。ターミナル内の矢印キーやその他のキーはターミナルで処理されます。
- **中断** — Shell で選択範囲がない状態の `Ctrl+C`、またはヘッダーの `^C` ボタンで、実行中のコマンドに割り込み（ETX `0x03`）を送ります。
- **コピー** — Shell と Output の選択範囲を `Ctrl+C` または `Ctrl+Shift+C` でクリップボードにコピーします。
- **貼り付け** — `Ctrl+V` または `Ctrl+Shift+V` でクリップボードのテキストをシェルに貼り付けます。
- **パス入力** — ファイルペインからファイル/フォルダーをドラッグするとパスが入力されます（上記参照）。
- **閉じる** — `×` ボタン、`toggleTerminal`（既定 `Ctrl+J`）、または `exit` 入力でペインを閉じます。表示切替のキーは Shell と Output 内からも有効であり、同じキーをシェルに送る必要がある場合は設定で割り当てを変更してください。ペインを閉じてもシェルのセッションは継続し、`exit` で終了します。

### `[openWith]`

拡張子ごとにファイルを開くアプリを指定します。キーは先頭のドットを除いた拡張子です。

```toml
[openWith]
md = "code"
txt = "notepad.exe"
pdf = "C:\\Program Files\\SumatraPDF\\SumatraPDF.exe"
```

複合拡張子はクォートできます。

```toml
[openWith]
"tar.gz" = "C:\\Tools\\ArchiveViewer\\ArchiveViewer.exe"
```

ディレクトリ、zip ナビゲーション、アーカイブ内部ファイルは既存の tfx 動作を維持します。

### `[[commands]]`

ユーザー定義コマンドの初回実行時は、内容を確認し、「今回の起動中のみ」または「再起動後も保持」を選んで許可します。キャンセルすると実行しません。右クリックとショートカットのどちらから実行しても同じ確認が必要です。承認はコマンドの定義と実行時の設定に結び付き、変更された場合は再承認が必要です。設定メニューの「ユーザーコマンドの承認」から個別または全件を取り消せます。全件取消には、設定から削除済みのコマンドも含まれます。他の tfx インスタンスのメモリ内にある起動中のみの承認は取り消されません。

永続承認は Windows ユーザーごとに `%LOCALAPPDATA%\Tfx\CommandTrust` に保存します。承認したコマンドは現在の Windows ユーザーの権限で実行され、別の選択項目や作業フォルダーにも適用されます。外部プログラムやスクリプトの内容、`PATH` による実行ファイルの解決先は承認後に変わることがあるため、参照先も含めて信頼できるコマンドのみ許可してください。Git 状態表示の承認とは別です。

保存済み承認の削除に失敗した場合、現在のインスタンスでは実行をブロックしますが、再起動後に記録が残る可能性があります。また、別のインスタンスで取消後に同じ内容を再承認すると、その間に照合していない待機中の実行を検出できない場合があります。

ファイルペインの右クリックメニューに表示される、ユーザー定義コマンドです。各エントリは外部プログラムを起動します（起動して放置 — tfx は出力を取得せず完了も待ちません）。これにより、インストール済みの任意のインタープリター（PowerShell / cmd / Git Bash / Python など）を、組み込みのスクリプト実行環境なしで利用できます。コマンドは、現在の選択がそのすべての条件に合致するときだけメニューに表示されます。

```toml
[[commands]]
name = "メモ帳で開く"
run = "notepad.exe {path}"

[[commands]]
name = "PNG を最適化"
run = "pwsh -File C:\\scripts\\optipng.ps1 {paths}"
extensions = ["png"]

[[commands]]
name = "ここで Git Bash を開く"
run = "C:\\Program Files\\Git\\bin\\bash.exe --login -i"
target = "folder"
selection = "single"

[[commands]]
name = "行数 / 単語数 / 文字数を数える"
run = "pwsh -NoProfile -File \"{scripts}\\wc.ps1\" {paths}"
target = "file"
terminal = true   # 出力を内蔵ターミナルペインに表示

[[commands]]
name = "git push"
run = "git -C {cwd} push"
target = "current"   # 現在のフォルダー対象。何も選択していなくても表示
requireGit = true    # Git 作業ツリー内のみ
terminal = true      # push の出力を出力タブに表示
shortcut = "ctrl+shift+p"   # キー押下で実行
```

別プロセスとして起動する場合（既定の `terminal = false`）、標準出力は**どこにも表示されません** — tfx は出力を取得せず、ウィンドウも保持しません。出力を見るには `terminal = true` にしてください。コマンドの標準出力 / 標準エラーがキャプチャされ、ターミナルペインの**出力（Output）タブ**（対話用の **Shell** タブとは別の読み取り専用タブ）に表示されます。出力タブに内容が入るとタブバーが表示されます。あるいは、起動するプログラム側でウィンドウを保持してください（例: `pwsh -NoExit ...`）。

#### 複数行スクリプト

`run` には、TOML の複数行リテラル文字列（`'''…'''`）でスクリプト全体を記述できます。本文はそのまま（エスケープ処理なし）扱われ、トークンは置換され、tfx はコマンド自身の `shell`（指定があれば）、なければ **`[terminal] shell`**（どちらも未設定なら PowerShell）でスクリプトを実行します。一時ファイルに書き出し、シェルに応じた形式で起動します（PowerShell → `.ps1` を `-NoProfile -ExecutionPolicy Bypass -File`、`cmd` → `.bat` を `/c`、`bash` / `sh` → `.sh`）。`terminal = true` と組み合わせると出力を確認できます:

```toml
[[commands]]
name = "画像情報"
extensions = ["png", "jpg", "jpeg", "gif"]
terminal = true
run = '''
$f = {path}
$img = [System.Drawing.Image]::FromFile($f)
Write-Output ("{0}  {1} x {2}  {3:N0} bytes" -f (Split-Path $f -Leaf), $img.Width, $img.Height, (Get-Item $f).Length)
$img.Dispose()
'''

# [terminal] shell に関わらず、特定のシェル（ここでは cmd）で実行:
[[commands]]
name = "ディレクトリ一覧"
target = "current"
terminal = true
shell = "cmd"
run = '''
@echo off
dir /b {cwd}
'''
```

パス系トークン（`{path}` / `{paths}` / `{stem}` など）は、引用符を付けずに独立した引数や式として記述します。tfx が PowerShell、cmd、Bash/sh に応じて値をリテラルに変換します。例えば PowerShell の `$f = {path}` は `$f = 'C:\pics\a.png'` になります。引用符やヒア文字列などの特殊な構文内にあるトークンは拒否されます。cmd ではシェルが展開する特殊文字を含むパスも拒否されます。

| キー | 型 | 既定 | 説明 |
| --- | --- | --- | --- |
| `name` | string | (必須) | メニューに表示するラベル。 |
| `run` | string | (必須) | 起動するコマンドライン。環境変数は展開されます。下記トークンを使えます。 |
| `extensions` | string 配列 | 全ファイル | 先頭のドットを除いた対象拡張子。省略または `["*"]` で全ファイル。 |
| `target` | string | `any` | `file` / `folder` / `current` / `any`。`file` / `folder` は選択項目に対して判定。`current` は選択を無視して**現在のフォルダー**を対象にし、何も選択していなくてもメニューに表示されます（空き領域を右クリック）。`git push` などフォルダー単位の操作に便利。 |
| `selection` | string | `any` | `single` / `multiple` / `any` — 選択数で限定。（`target = "current"` のときは無視されます。） |
| `requireGit` | bool | `false` | `true` のとき、現在のフォルダーが Git 作業ツリー内のときだけメニューに表示されます。 |
| `terminal` | bool | `false` | `true` のとき、別プロセスを起動する代わりに、コマンドの標準出力 / 標準エラーを内蔵ターミナルペインの読み取り専用**出力（Output）タブ**に流します。ペインが開き、自動的に出力タブへ切り替わります。 |
| `shortcut` | string | (なし) | キーボードショートカット。`[shortcuts]` と同じ文法（例: `"ctrl+shift+g"`）。現在のコンテキストがコマンドの条件に合致するとき、押下で実行されます。コンテキストメニューではコマンド名の横に表示されます。コマンドのショートカットは組み込みより優先されます。 |
| `shell` | string | (なし) | このコマンドの複数行 `run` スクリプトを実行するシェル（例: `"cmd"` / `"pwsh.exe -NoLogo"` / `"bash"`）。このコマンドに限り `[terminal] shell` を上書きします。単一行コマンド（自身で実行ファイルを指定）では無視されます。 |

単一行コマンドでパス系トークンを使う場合は、直接起動できる実行ファイルに、引用符なしの独立した引数として渡します。PowerShell の `-File` では、指定したスクリプトの引数にできます。シェルのコードを直接記述する場合は複数行形式を使い、バッチファイル経由のランチャーでは実行ファイル本体を指定してください。

`run` 内で置換されるトークン:

- `{path}` — 最初に選択した項目のフルパス（何も選択していなければ現在のフォルダー）。
- `{paths}` — 選択したすべての項目（スペース区切り。何も選択していなければ現在のフォルダー）。
- `{dir}` — 項目が置かれているフォルダー（最初の項目の親。何も選択していなければ現在のフォルダー）。
- `{name}` — 最初の項目の拡張子**あり**ファイル名（例: `report.pdf`）。
- `{stem}` — 拡張子**なし**ファイル名（例: `report`）。
- `{ext}` — 拡張子のみ（ドットなし。例: `pdf`。フォルダーの場合は空）。
- `{cwd}` — 選択の有無に関わらず、現在のフォルダー。
- `{scripts}` — `config.toml` と同じ場所の `scripts` フォルダー（`Tfx.exe` と同じ場所に必要に応じて自動作成）。絶対パスを書かずに設定と一緒にスクリプトを配布できます。例: `run = "pwsh -File \"{scripts}\\wc.ps1\" {paths}"`。（パス系トークンと異なり `{scripts}` は引用符なしで置換されるため、空白を含む可能性がある場合は自分で引用符で囲んでください。）

すべての条件が合致したときのみコマンドが表示されます。例: `extensions = ["png", "jpg"]` と `selection = "single"` を指定すると、`.png` または `.jpg` を 1 つだけ選んだときにのみ表示されます。`name` または `run` が欠けたエントリは設定警告として報告され、無視されます。

## 例

### カラーサンプル

次のサンプルは、現在の Windows WPF テーマに反映されるカラーキーだけを使っています。どれか 1 つを `config.toml` にコピーして、トークン単位で調整できます。

#### Evergreen Terminal

黒と緑のコントラストを強めた、ターミナル風の配色です。

```toml
version = 1

[colors]
fileListBackground = "#020603"
headerBackground = "#050A06"
fileListRowSelected = "#12351E"
fileForeground = "#D8FFE0"
directoryForeground = "#67E887"
secondaryForeground = "#78A883"
headerForeground = "#9DF2AA"
titleBarBackgroundActive = "#0F3A1A"
titleBarBackgroundInactive = "#07150A"
paneBorderInactive = "#1A4A27"
paneBorderActive = "#4CAF65"
paneBorderKeyboardTarget = "#8DFF9E"
splitHandleActive = "#67E887"
```

#### Amber Desk

アクティブペインの差が分かりやすい、暖色のアンバー配色です。

```toml
version = 1

[colors]
fileListBackground = "#120800"
headerBackground = "#1C0D00"
fileListRowSelected = "#3A2406"
fileForeground = "#FFE7B0"
directoryForeground = "#FFB84D"
secondaryForeground = "#B87928"
headerForeground = "#FFD36A"
titleBarBackgroundActive = "#4A2A08"
titleBarBackgroundInactive = "#1C0D00"
paneBorderInactive = "#5A3510"
paneBorderActive = "#B87928"
paneBorderKeyboardTarget = "#FFD36A"
splitHandleActive = "#FFD36A"
```

#### Frost Graphite (Light Mode)

ライトモード用のグラファイト配色です。明るい環境向けで、ディレクトリは緑系アクセントで残します。

```toml
version = 1

[colors]
fileListBackground = "#F7FAF5"
headerBackground = "#EAF3E7"
inputBackground = "#FFFFFF"
fileListRowAlternate = "#EEF6EB"
fileListRowHovered = "#E3F1DE"
fileListRowSelected = "#DDEFD8"
fileListRowSelectedForeground = "#102014"
fileForeground = "#18221A"
directoryForeground = "#167A3A"
secondaryForeground = "#5D6B60"
headerForeground = "#1C6B37"
titleBarBackgroundActive = "#D5EBD0"
titleBarBackgroundInactive = "#EAF3E7"
paneBorderInactive = "#C5D5C2"
paneBorderActive = "#6AA66F"
paneBorderKeyboardTarget = "#17813A"
splitHandleActive = "#17813A"
folderTreeSelectedInactive = "#E3F1DE"
disabledForeground = "#8A958C"
scrollbarThumb = "#AFC3AD"
scrollbarThumbHovered = "#91AB91"
scrollbarThumbDragging = "#739172"
```

## エラー処理

tfx は次のような内容を設定エラーとして扱います。

- `size: 13` のような不正な代入構文
- 未対応のトップレベル `version`
- `ui`、`mono`、`terminal`、`openWith` が文字列ではない
- `size` が `8` から `40` の範囲外
- カラー値が `"#RRGGBB"` 文字列ではない
- 透明度が `0` から `1` の範囲外
- 未知のショートカット修飾キーまたはキー
- ショートカット衝突

エラーがあっても tfx は起動を継続し、該当設定は組み込み既定値にフォールバックします。
