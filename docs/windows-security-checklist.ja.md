# Windows 版 tfx セキュリティチェックリスト

対象は [soiroll/tfx-for-windows](https://github.com/soiroll/tfx-for-windows)。[macOS 版の監査記録](../SECURITY_AUDIT_HANDOFF.md)から共通項目を抽出し、Windows 固有のパスや権限を加えた。以下は確認項目であり、末尾の「2026-12-19 再監査結果」に今回のコード確認、修正と検証状況を記録した。

## 監査の準備

- [ ] 対象のコミット、Windows、.NET、Git、WebView2 のバージョン、設定と実行権限を記録する。
- [ ] 各入口から OS 呼び出しまで追跡し、結果を「確認済み」「問題あり」「対象外」「未確認」に分ける。コード、再現条件、試験結果、修正コミットと残る制約を記録する。
- [ ] 使い捨て VM、テストユーザー、一時ディレクトリと無害なマーカーを使用する。別ボリュームやネットワーク共有も専用領域で検証する。

## 優先度 高

### Git とフォルダ閲覧

- [ ] 自動更新やフォルダ閲覧による最初の Git 起動前に、リポジトリ単位の明示承認が適用され、旧 trustedRoots だけで起動しないことを確認する。worktree、`.git` ファイル、junction、シンボリックリンク、UNC、大文字小文字を含める。
- [ ] リポジトリ設定、include、参照先の変更時に信頼が再評価されるか確認する。clean/process filter や fsmonitor 等が外部プログラムを起動する条件と確認直後の競合を評価する。
- [ ] `git.exe` の探索で書き込み可能なカレントディレクトリや PATH 上の意図しない実行ファイルが選ばれないか確認する。引数、環境変数、タイムアウト、出力上限、キャンセル時の子プロセスも調べる。
- [ ] 未信頼フォルダを開いてもテスト用ヘルパーが動かず、信頼の追加・変更・解除が期待どおり反映されることを検証する。

### コピー・移動・上書き

- [ ] 同一・別ボリューム、ドラッグ、クリップボード、シェル API、`Microsoft.VisualBasic.FileIO` の各経路を確認する。
- [ ] エラー、キャンセル、容量不足、列挙失敗、コピー先の競合で原本と第三者のファイルが残り、後始末が操作専用の一時領域に限定されることを検証する。
- [ ] コピー中の原本の変更・子ファイル追加、移動先の差し替え、開いたファイル、複数操作の競合を検証する。検証と削除を完全に不可分にできない場合は制約を記録する。
- [ ] ACL、所有者、属性、日時、代替データストリーム、`Zone.Identifier`、ハードリンクを調べる。NTFS、FAT / exFAT、SMB 等で保持できない場合の移動元の扱いを確認する。
- [ ] 大文字小文字、末尾の空白・ドット、予約デバイス名、長いパス、UNC、ドライブ相対パス、再解析ポイントによる衝突や自己コピーを検証する。

### ZIP

- [ ] 閲覧・プレビュー・コピー・展開前に、`..`、絶対パス、ドライブ指定、UNC、デバイスパス、区切り文字の混在、ADS、予約名、名前の重複や大文字小文字の衝突を検証する。
- [ ] 展開先の外に書き込めないことと、junction / symlink の差し替えで境界を越えないことを確認する。既存ファイルを保持し、専用領域から安全に確定する。
- [ ] CRC、サイズ不一致、壊れた ZIP、ZIP64、暗号化、ネスト ZIP と特殊属性の対応を確認する。失敗時の後始末を検証する。
- [ ] 個別・合計の展開サイズ、件数、圧縮率、メモリ、時間、一時ディスクとキャンセルを確認する。複数選択全体、プレビュー、外部アプリへのドラッグも対象とする。
- [ ] `%TEMP%` のアクセス権、予測可能な名前、既存リンク、古いキャッシュ、終了時・強制終了後の残存、`Zone.Identifier` の引き継ぎを確認する。

### ユーザーコマンドと端末

- [ ] 設定ファイル変更でコマンドやショートカットが変わる経路を調べ、実行内容の承認、変更時の再確認、取り消しを確認する。
- [ ] ファイル名や環境変数の逐次置換を調べる。引用符、空白、改行、`&`、`|`、`%`、`!`、PowerShell の `$()` とプレースホルダーを含む名前を無害な引数表示で検証する。
- [ ] `cmd.exe`、PowerShell、`.bat` / `.cmd`、`.lnk`、`ShellExecute` の解析規則を個別に確認し、可能な入口では実行ファイルと引数を分離する。
- [ ] 端末へのドロップや実行ファイルへのドロップで制御文字が入力されないか、プロンプトか実行中プログラムか不明な状態で意図しない入力が起きないか検証する。
- [ ] OSC によるパス情報、クリップボード操作、端末出力のサイズ、ConPTY と子プロセスの終了処理を確認する。

## 優先度 中

### WebView2・Markdown・HTML・PDF

- [ ] README に記載されたスクリプト、ナビゲーション、iframe、新規ウィンドウ、ダウンロードの制御を実際の WebView2 設定とイベントで検証する。ホストメッセージは送信元とフレームも確認する。
- [ ] 外部画像の許可が選択文書に限定されること、UNC、ネットワークドライブ、junction / symlink や差し替えで文書外のファイルを読まないことを検証する。
- [ ] 本文・行長・表のセル数・画像の総バイト数、枚数、画素数・デコード後の大きさ・処理時間・キャンセルを確認する。
- [ ] PDF の外部レンダラーの検出、信頼する実行ファイル、Job Object、タイムアウト、ネットワーク権限、キャッシュと削除を確認する。実行ファイルの製品情報は自己申告として扱う。
- [ ] README にある Shell thumbnail provider のインプロセス実行を評価し、プレビュー時にサードパーティ拡張が動く条件と設定を確認する。

### クリップボードと外部アプリ

- [ ] 外部プロセスが書ける移動フラグだけで通常の貼り付けが移動にならないことを確認する。アプリ内の切り取りをクリップボード世代と URL に結び付け、明示的な移動操作を区別する。
- [ ] DIB / DIBV5、画像、RTF、HTML、CSV、URL と遅延レンダリングの容量・デコード後のサイズを制限し、名前競合で既存ファイルを保護する。
- [ ] `.lnk`、`.url`、Open With、ファイル関連付け、シェル拡張の自動実行と明示操作を区別し、引数や URL スキームを確認する。

### IPC・設定・配布

- [ ] `TFX_PARENT_PID` によるフォルダ転送の通信手段、ACL、送信元認証、PID 再利用、パス、サイズ、頻度、待ち時間を確認する。PID だけを送信元認証とみなさない。
- [ ] `config.toml` と保存状態の ACL、リンク、置換競合、読み込みサイズ、構文エラー、秘密情報のログ出力を確認する。
- [ ] GitHub Actions とスクリプトの起動条件、通信、ログと成果物の送信先を確認し、個人利用の方針に合うか判断する。
- [ ] NuGet、WebView2、同梱 JavaScript、PDF ツールの版、取得元、ハッシュ、ライセンス、既知 advisory と再現手順を調べる。
- [ ] ビルド・ZIP・インストーラーの削除や上書き対象を確認する。公開する場合は Authenticode の署名者、ハッシュ、成果物、ソースコミット、タグの対応を検証する。
- [ ] 実行時・更新時・プレビュー時の通信先、テレメトリ、エラー報告、外部画像取得を棚卸しする。

## 会話で確定した共通方針（2026-12-19）

以下はこのプロジェクトで選択された安全性の基準であり、Windows 版への実装済み・検証済みを意味しない。Windows 版では各項目をコードと実機で確認する。

- Git 状態の自動取得はリポジトリ単位の明示的な信頼後に限る。信頼は設定変更時に再評価でき、ユーザーが取り消せること。信頼済みでも Git の設定が起動する外部プログラムは別途評価する。
- 設定内のシェルコマンドは新規追加・変更時に内容を確認して承認する。承認をコマンド名だけでなく本文、シェル、引数、実行条件に結び付ける。パスなどの値をテンプレート本文へ連結せず、データ引数として渡す。
- 現在のユーザー権限でのファイル操作と内蔵端末を維持する。未信頼入力を開いただけでコード実行やデータ損失が起きないことを境界条件にする。
- 別ボリューム移動で内容・属性・移動元の整合性を確認できない場合は、原本を残してエラーにする。コピー途中の失敗や競合では、操作が所有していないコピー先を削除しない。
- 端末へのファイルドロップでは制御文字を拒否する。シェルの入力待ち状態を確実に識別できない場合、パスを端末へ自動送信せず、利用者が確認して貼り付ける形にする。
- Markdown 画像は文書配下の通常ファイルだけ自動表示する。文書外のファイルや外部 URL は、利用者の明示操作まで取得しない。外部 URL を明示許可した場合は相手先への通信が発生する。
- パスや操作要求をシステム全体へ通知する方式を避け、現在のユーザーと対象インスタンスに限定した認証済みローカル IPC を使う。Windows では named pipe 等の選定方式について、ACL だけでなく接続元の SID・PID、対象インスタンス、要求サイズ・頻度・タイムアウトを確認する。
- 個人利用はローカルビルド・ローカル成果物を基本とし、自動 CI、成果物アップロード、自動公開を行わない。Windows リポジトリのワークフローだけでなく、GitHub 側の設定や外部公開済み成果物は本チェックリストでは未確認。

## 監査記録から引き継ぐ残存リスクと未検証事項

[macOS 版の監査記録](../SECURITY_AUDIT_HANDOFF.md)で確認した制約を Windows 版にも適用できるか、個別に検証する。以下は Windows 版で確認済みの不具合ではない。

- OS のファイル操作は、検査と操作を別々に行う限り完全に不可分にはできない。同一ユーザー権限の別プロセスが確認直後にファイル、ディレクトリ、Git 設定を書き換える競合を評価する。Windows のファイルハンドル、再解析ポイント、共有モード、排他的 rename の保証範囲を確認し、状態が変わった場合は原本を削除しない。
- 別ボリューム・ネットワーク共有・リムーバブル媒体で、ACL、所有者、代替データストリーム、`Zone.Identifier`、属性、時刻をどこまで保持できるか未確認。保持や原本との一致を確認できない条件では移動完了としない。障害や強制終了後の復旧方法も記録する。
- Git の承認確認とプロセス起動の間に設定が差し替わる競合は、macOS 監査で残る制約として記録されている。Windows でも検証と起動の間の競合、信頼済みリポジトリの外部ヘルパーを確認する。
- ZIP の一時領域やコピー用ステージは、アプリ・OS の強制終了後に残る可能性がある。Windows の `%TEMP%` ACL、再解析ポイント、予測可能な名前との競合、後続起動時の安全な清掃を確認する。README 記載の 100,000 件・10 GiB は実装上の上限の説明であり、安全性や実機性能の検証結果ではない。
- 明示許可された外部画像取得、承認済みコマンド、内蔵端末、Quick Look 相当のシェル拡張や外部アプリは、外部通信または現在のユーザー権限で動作し得る。許可の表示と実際の通信・子プロセスの範囲を確認する。
- IPC 認証情報や秘密情報を端末の子プロセスへ継承させない。プロセス継承が必要な設計なら、他の同一ユーザープロセスから再利用できる範囲と影響を明示して評価する。
- Windows の対象ソース全体、実機動作、競合再現、外部公開設定、依存関係の advisory は未監査。チェック結果を記録する際は、対象コミット・OS・ランタイム・試験条件を必ず添える。

## 結果記録

| 項目 | 状態 | 根拠と試験 | 修正・残る制約 |
| --- | --- | --- | --- |
| 例 | 未確認 | 対象コミット、ファイルと行、試験条件 | 修正コミット、未検証の環境 |
| Windows 版全体 | 未確認 | README と構成一覧の確認のみ | ソース全体、Windows 実機、GitHub 側設定、依存関係と公開状況を別途監査 |

README に記載された防御も、対象コミットのコードと実行結果を確認してから「確認済み」にする。

## 2026-12-19 再監査結果

監査開始時のコミットは `83ea0968461cab85072e8a45849db4c4a1fdf594`（0.10.4）。WSL から Windows の既存 .NET SDK を利用した。PATH 上の PortableGit の実体を実行せずに確認したところ、PE の ProductVersion は `2.37.3.windows.1` だった。後続版にセキュリティ修正があるため更新が必要である（[公式 FAQ](https://gitforwindows.org/faq.html)、[Git for Windows advisories](https://github.com/git-for-windows/git/security/advisories)）。Windows、WebView2 Runtime の実バージョンと使い捨て VM での攻撃条件の実行は未確認。以下の「静的確認」はコードに該当する防御が存在することを意味し、Windows のすべての実行条件で成立することを保証しない。

### Git 状態表示

修正コミットは `66c70e2`（Require fingerprinted Git status approval and support PortableGit）。

過去の `4ec76e3` で `[git].trustedRoots` による自動実行の制限を導入していた。パスだけの承認が問題であり、同じパスのリポジトリ、設定、参照先が差し替えられても信頼を再評価できなかった。参照した macOS 最新ソースは [GitRepositoryTrust.swift](https://github.com/soiroll/tfx/blob/main/tfx/Git/GitRepositoryTrust.swift)（blob `7213085fe22514c084d158ed5a69921802cf6361`）と [GitStatusReader.swift](https://github.com/soiroll/tfx/blob/main/tfx/Git/GitStatusReader.swift)（blob `9442a94a862dd0fbe54c54bb02431d31ebd0d692`）。事前のファイルシステム発見、実体と設定内容の指紋、起動前後の再確認、承認と起動の直列化という契約を採用した。

| 確認項目 | 状態・根拠 | 残る制約 |
| --- | --- | --- |
| 最初の Git 起動前の承認 | 修正済み。 [GitTrustSnapshot.cs](../Tfx.Core/GitTrustSnapshot.cs)、[MainWindow.GitStatus.cs](../src/Views/MainWindow/MainWindow.GitStatus.cs)、[GitStatusReader.cs](../src/Services/GitStatusReader.cs)。旧パス登録は無効。明示承認後のみ起動。 | Windows UI 操作と外部ヘルパーのマーカー試験は未実施。 |
| ルートとメタデータ | Windows のボリューム ID・ファイル ID と設定内容 SHA-256 を照合。異なる最寄りの作業ツリーを拒否。 | Windows 版は worktree の `.git` ファイル、再解析ポイント、UNC、ネットワークドライブを拒否する。大文字小文字の別表記は承認を共有しない。 |
| 設定由来の外部実行 | 基本的な設定の許可リスト、64 KiB 上限、include・filter・拡張設定・commondir・config.worktree・alternate を拒否。Git 実行中は設定ファイルの書き込み・削除共有を禁止。 | 許可リスト外の正常なリポジトリも拒否する。同一ユーザーによる上位ディレクトリ・他の Git メタデータの競合、検査と実行の非不可分性は残る。 |
| Git 実行ファイルと環境 | 標準 Program Files の Git for Windows または `[git].executable` で明示指定した PortableGit を絶対パスで起動。実行ファイルのパス・SHA-256 も承認指紋に含め、実行中の書き換え・削除共有を禁止。作業ディレクトリを Git のインストール先に設定し、環境を限定して system/global config、FS monitor、hooks、サブモジュール再帰、lazy fetch、プロトコルを抑制。 | インストール先が信頼できることが前提。付属 DLL・実行ファイル以外を一括で指紋照合しない。実機で Git のバージョン・設定の挙動を確認する必要がある。 |
| 資源制限 | 8 Mi 文字の stdout 上限、8秒の待機、Job Object のメモリ・子プロセス制限とキャンセル。 | Job Object 割当は起動直後に行うため、その間の競合は残る。 |
| 承認の保持・解除 | 起動中のみの承認はメモリに保持。永続承認は `%LOCALAPPDATA%\Tfx\GitTrust\<SHA256(リポジトリルート)>.trust` にリポジトリごとの指紋を保存する。[GitApprovalStore.cs](../src/Services/GitApprovalStore.cs) はユーザー専用 ACL、通常ファイル、ハードリンク数、指紋書式を確認。変更検知時と明示解除時に取り消す。 | 同一ユーザーの別プロセスによる永続承認の書き換え、複数インスタンスの競合、ACL が異なる環境での保存・再起動・取り消しは実機試験対象。 |

受け入れ試験では、通常のリポジトリの初回承認、起動中のみの承認の消失、永続承認の再起動後の復元、両モードの切替、両ペインでの取消、設定差し替え後の拒否、未承認リポジトリ内の無害な外部ヘルパーの未実行、PATH 上の偽 Git の未実行を隔離環境で確認する。

### その他の監査項目

Git 以外の以下の結果は開始時点のコードに対する静的監査である。

| 項目 | 状態・コード根拠 | 残る確認・対策 |
| --- | --- | --- |
| コピー・移動・上書き | 部分確認。[ShellFileOperation.cs](../src/Services/ShellFileOperation.cs) の Shell `IFileOperation` を通常のコピー・移動で使用。進捗、キャンセル、衝突処理は Shell に委ねる。 | 別ボリューム・容量不足・途中の差し替え・原本保持・ACL/ADS/ハードリンク等の維持は未検証。 |
| ZIP | 部分確認。[ArchiveExtraction.cs](../Tfx.Core/ArchiveExtraction.cs) は予約名、禁止文字、ドット成分、大小文字衝突、出力パスを検査し、10 GiB・10万件の上限と GUID ステージを使用する。 | CRC・ZIP64・暗号化・圧縮率、親の再解析ポイント差し替え、展開前後の ACL・Zone.Identifier・孤立ステージ、プレビュー・ドラッグの合計制限は実機未検証。 |
| ユーザーコマンド | 問題あり。[CommandRunner.cs](../src/Services/CommandRunner.cs) は設定されたコマンドを外部プロセスとして起動する。内容・シェル・実行条件の承認指紋と変更時の再承認は確認できなかった。 | `ShellScriptTemplate` の値置換境界、cmd/PowerShell/WSL の各解析規則を別途検証する。 |
| 端末ドロップ | 問題あり。[MainWindow.Terminal.cs](../src/Views/MainWindow/MainWindow.Terminal.cs) の `Terminal_FileDrop` は引用したパスを ConPTY に自動送信する。制御文字拒否とプロンプトの入力待ち確認が不足。 | 手動貼り付けへの変更、OSC・クリップボード・出力量・子プロセスを確認する。 |
| WebView2・Markdown・HTML | 部分確認。[MainWindow.Preview.cs](../src/Views/MainWindow/MainWindow.Preview.cs) には JavaScript、frame、新規ウィンドウ、ダウンロード、権限要求、外部 URI の抑止、CSP、Markdown の生 HTML 無効化、外部画像の明示許可がある。 | 送信元、UNC・ネットワークドライブ・リンク差し替え、画像枚数・総デコード量・処理時間を実機検証する。 |
| PDF・Shell thumbnail | 部分確認。[AppSettings.cs](../src/Models/AppSettings.cs) と [PdfPreviewRenderer.cs](../src/Services/PdfPreviewRenderer.cs) に 500 MiB 既定上限、外部 renderer の PATH 自動検出既定無効、引数分離・Job Object 256 MiB・8秒制限がある。Shell thumbnail provider は既定で有効。 | 第三者 Shell 拡張がインプロセスで動作する。renderer の信頼、ネットワーク、キャッシュ削除と Job Object の実機適用は未確認。 |
| クリップボード | 問題あり。[MainWindow.FileOps.cs](../src/Views/MainWindow/MainWindow.FileOps.cs) は外部が書ける Preferred DropEffect=Move を通常貼り付けの移動判断に使用する。アプリ内 cut の世代照合は確認できない。 | 外部の通常貼り付けをコピーにし、内部 cut と世代・ファイル一覧を結合する。DIB/RTF/HTML/CSV 等の容量・デコード制限も要確認。 |
| 外部アプリ | 未確認。Shell 関連付け、Open With、リンクの明示操作経路が存在する。 | `.lnk`、`.url`、URL スキーム、引数、Shell 拡張の自動起動境界は実機試験が必要。 |
| IPC | 問題あり。[InstanceLink.cs](../src/Services/InstanceLink.cs) は CurrentUserOnly の named pipe と PID 名、500ms 接続制限、32,768文字・2秒読込制限を使用する。接続元 PID/SID、対象インスタンス認証、応答確認・頻度制限は確認できなかった。 | PID 再利用・同一ユーザーの別プロセスを考慮した認証を設計する。[ConPty.cs](../src/Services/ConPty.cs) は親環境を複製するため秘密情報継承も検証する。 |
| 設定・状態保存 | 問題あり。[AppConfig.cs](../src/Models/AppConfig.cs)、[MainWindow.xaml.cs](../src/Views/MainWindow/MainWindow.xaml.cs) で無制限の ReadAllText を確認。 | サイズ、ACL、リンク、置換競合、秘密ログを制限・検証する。 |
| CI・配布 | 方針と不一致。[build.yml](../.github/workflows/build.yml) は push/PR で自動 CI を実行し、結果を7日間アップロードする。[scripts](../scripts/) に署名タイムスタンプ通信とビルド成果物の削除・置換が存在する。 | 個人利用方針に合わせたワークフロー変更、削除対象の実行時検査、署名者・タグ・成果物の対応、GitHub 側設定は未確認。 |
| 依存・通信 | 部分確認。NuGet lock に Markdig 0.37.0、WebView2 SDK 1.0.2592.51 等の contentHash があり、[NOTICE](../NOTICE) に xterm 5.3.0、addon-fit 0.8.0、addon-unicode11 0.6.0 の記録がある。 | WebView2 Runtime、同梱アセットの上流とのバイト照合、すべての advisory、実行時ネットワーク・テレメトリの実測は未確認。 |

NuGet の [Markdig 0.37.0](https://www.nuget.org/packages/Markdig/0.37.0)、[WebView2 SDK 1.0.2592.51](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2592.51) の掲載情報と、[xterm 5.3.0 の依存情報](https://deps.dev/npm/xterm) を確認した。xterm は旧パッケージ名が非推奨である。[OSV](https://osv.dev/) の querybatch API で、Markdig 0.37.0、Microsoft.Web.WebView2 1.0.2592.51、Microsoft.NET.ILLink.Tasks 10.0.15、xterm 5.3.0、xterm-addon-fit 0.8.0、xterm-addon-unicode11 0.6.0 の6件について既知 advisory を照会した。該当結果は0件だった。実行時ランタイム、テスト依存、データベース未収録の脆弱性、同梱アセットの上流との一致は別途確認が必要である。

### 今回のローカル検証

- `dotnet.exe test Tfx.Tests/Tfx.Tests.csproj --no-restore --configuration Release --disable-build-servers` — 最終版を Windows で222件成功、失敗0件。設定変更、危険な設定、過大設定、worktree マーカー、代替メタデータ、リンク、設定ファイルの実体差し替え、永続承認の保存・再読込・更新・取消、不正な承認ファイル、起動拒否、実行ファイル変更と PortableGit ラッパー解決を含む。永続承認の試験はテスト専用ディレクトリを使用した。
- `dotnet.exe build Tfx.csproj --no-restore --configuration Release --disable-build-servers` — 作業途中の WPF 本体ビルドは成功、警告0件、エラー0件。PortableGit 対応追加後の本体ビルドは利用者側で実施する方針のため未実施。
- `git diff --check` — 成功。

依存の再取得、公開、インストーラー作成、攻撃ヘルパーの実行、実際の PortableGit の起動、Windows UI と本番用永続承認ストレージの実機受け入れ試験は行っていない。

2026-12-19 の追加検証では、利用者が指定した既存の PortableGit を `TFX_TEST_GIT_EXECUTABLE` に設定し、テスト専用のローカルリポジトリに対して `ReadAsync_ReportsUntrackedFileAndBranchWithConfiguredGit` を Windows で実行した。承認指紋の取得、承認済みの Git プロセスの起動、ブランチ名と未追跡ファイルの取得に成功した。Windows UI の右クリックメニューと本番用承認ストレージの受け入れ試験は引き続き未実施である。
