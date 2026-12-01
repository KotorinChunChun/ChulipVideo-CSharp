# ChulipVideo C#版の配布手順

0.2.1から、本体対応Inno形式のsetup.exe・製品別配布台帳・SHA-256を追加します。この形式は親KotorinToysの`dev/scripts/publish-packages.ps1 -Products ChulipVideo`と`build-installers.ps1`で生成し、`publish-releases.ps1`で固定先ChulipVideo-CSharpへ公開します。以下は従来の単体ZIP生成手順で、削除・置換せず残します。[導入方法](install.md)を参照してください。

Windows 11 x64向けの自己完結型ZIPを作ります。.NET Desktop Runtime 10 x64は同梱し、FFmpegは利用者の既存の実行ファイルを指定して使用します。インストーラーは生成しません。

## 配布前の準備

1. `src/ChulipVideo/ChulipVideo.csproj`の`Version`と`tool.json`の版をそろえます。`AssemblyVersion`と`FileVersion`は`Version`から生成します。
2. `dev/history/vX.Y.Z/`の要求・実装報告・検証結果を更新します。実デスクトップでの確認と自動テストの結果を区別して記録します。
3. .NET 10 SDKとPowerShell 7を使用し、変更に対応するビルド・テストを完了します。

```powershell
cd C:\develop\KotorinToys\tools\ChulipVideo
./dev/scripts/build.ps1
./dev/scripts/test.ps1 -Ffmpeg 'C:\任意の場所\ffmpeg.exe'
```

## 同じ系列の訂正版

軽微な不具合や配布物の訂正は、元の`vX.Y.Z`ブランチで修正します。3成分版の初回訂正は`vX.Y.Z.1`、既存の4成分版は現在の第4成分を1つ増やします。公開前の作り直しは同じ番号で続け、一度公開した番号は再利用しません。今後の版にも修正が入るようmainへ反映します。[共通の訂正公開手順](https://github.com/KotorinChunChun/KotorinToys/blob/main/docs/development/corrected-releases.md)

公開時は次の順で進めます。

1. 元の版・タグ・採用ソースと、通常版／開発版の区分を確認します。旧Release本文と区分を版別記録へ控えます。
2. 旧Releaseを先に取り下げ、Gitタグを保持します。親の`config/withdrawn-releases.json`へ記録し、公開索引で旧版が候補から消えたことを確認します。
3. 訂正版の実行ファイル、製品定義、タグ、配布名、台帳に同じ4成分版を使います。本文を訂正後の仕様と配布情報に整え、通常版／開発版の区分を引き継いで公開します。親の標準Inno公開では整えたMarkdownを`-CorrectionNotes`で渡します。
4. 公開索引を更新し、GitHubとKotorinToysで訂正版が選ばれることを確認します。

最初の4成分Inno版を公開する前に、4成分対応のKotorinToys本体を3成分版の更新経路で利用者へ届けます。インストーラー本文には、親の共通テンプレートにあるMicrosoft Edgeのダウンロード手順へのリンクを含めます。

ChulipVideoの正式導入は標準Inno形式で、製品IDは`KotorinToys.ChulipVideo`を引き継ぎます。親のテンプレートがこのIDをAppIdへ、製品版の全成分をAppVersionへ渡します。現在の配布区分は未署名開発版です。訂正を理由に署名要件や配布形式を切り替えません。実配布時には完成したsetupの署名状態・SHA-256・導入登録のDisplayVersionを確認します。

3成分版の実ファイル情報は末尾0付きの4成分として格納されます。タイトルと管理IPCは3成分で返し、訂正版の第4成分が正なら4成分で返します。設定は従来の`%LOCALAPPDATA%\KotorinToys\ChulipVideo\settings.json`を使い、動画別の設定と手順も既存の保存先を引き継ぎます。実配布前には隔離した初回導入・旧版からの更新・正常終了後の設定と手順の保持を確認します。

次のCLI試験は版別logs内のコピーで3成分版、初回訂正、2桁の第4成分をビルドし、実ファイル・非表示の管理IPC・設定と手順の保持を確認します。`-Package`を付けると3成分版と初回訂正の自己完結型ZIPも作り、版・製品ID・全ファイルのSHA-256・公開原稿の参照先を検査します。試験では隔離コピーの.NET実行用パックにMicrosoft公式の最新修正版を指定します。これはテスト用の版で、現行の版番号や正式導入へ適用する操作は含みません。

```powershell
cd C:\develop\KotorinToys\tools\ChulipVideo
./dev/scripts/test-corrected-releases.ps1 -HostRoot C:\develop\KotorinToys -Package
```

## ZIPの生成

```powershell
cd C:\develop\KotorinToys\tools\ChulipVideo
./dev/scripts/package.ps1
```

スクリプトはcsprojの版を読み取り、`dev/history/vX.Y.Z/logs/package-日時-識別子/`を新規作成します。`dotnet publish -c Release -r win-x64 --self-contained true`を実行し、ビルド中間物もこの実行専用フォルダーへ分けます。既存の成果物や実行中の開発EXEを上書きせず、失敗時のログも残します。初回はNuGetから.NETランタイムパックを取得する場合があります。

| 生成物 | 用途 |
| --- | --- |
| `ChulipVideo-CSharp-vX.Y.Z-win-x64.zip` | 利用者へ配布するZIP |
| `SHA256SUMS.txt` | 配布ZIPのSHA-256 |
| `release-notes.md` | 公開本文の原稿。版の操作ガイド・実装報告へのリンクを含む |
| `package-manifest.json` | 元コミット・未コミット変更・ランタイム版・同梱全ファイルのサイズとSHA-256 |
| `verification.log` | 成果物の検査結果 |
| `publish.log`、`package-error.log` | 発行ログ、失敗した場合のエラー |
| `publish/`、`payload/`、`build/` | 発行物・検査対象の配布内容・ビルド中間物 |

ZIPにはアプリの実行物、依存関係表から許可したランタイム、.NETのライセンス・第三者通知、配布用README、`docs/guide.md`、`docs/kotorintoys-integration.md`、`tool.json`、`config/shortcuts.json`を含めます。製品のルートにLICENSE/NOTICEがある場合はそれも含めます。`dev/`、`.local/`、試験素材、デバッグシンボル、ユーザー設定、FFmpegは含めません。

配布用`tool.json`の実行先だけを`ChulipVideo.exe`へ変更し、.NET同梱の説明を反映します。リポジトリの`tool.json`や親KotorinToysのカタログ・公開状態は変更しません。

スクリプトは自己完結型の必須DLL・ランタイム設定・製品版を検査し、ZIPを再読込して全項目の相対パス・サイズ・SHA-256をpayloadの台帳と照合します。検査成功は配布内容の整合性を示します。画面操作や動画の書き出しが正常であることは、別途実施した当該版のテスト結果で確認してください。

## 公開

公開先リポジトリ、対象コミット、タグ、公開版かプレリリースかを確定してから公開します。生成直前の`package-manifest.json`で元コミットと未コミット変更を確認し、公開対象ソースと配布物を一致させてください。

公開先が確定したら、`package.ps1 -RepositoryUrl 'https://github.com/所有者/リポジトリ'`で最終成果物を生成します。引数は確定した実際のURLに置き換えてください。指定がない場合、本文のリンクはローカル確認用になります。URLを指定すると公開先のタグ`vX.Y.Z`にある操作ガイドと実装報告へのリンクを生成します。

公開用の成果物はZIPと`SHA256SUMS.txt`です。`release-notes.md`は公開本文に使用し、リンク先が閲覧できることを確認します。本文の検証説明は対象版の報告に合わせます。`publish/`、`payload/`、`build/`、生ログは公開添付しません。

このスクリプトはGitHubリポジトリの作成、push、タグ作成、release公開、親KotorinToysへの導入登録を行いません。ChulipVideoの独立Git管理を維持し、単体配布と親カタログの更新を別の作業として扱います。

公開後は添付ZIPを取得し、同じreleaseの`SHA256SUMS.txt`と照合します。PowerShellでの確認例です。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\ChulipVideo-CSharp-vX.Y.Z-win-x64.zip'
```

利用者向けの起動、FFmpeg指定、設定の保存先、更新、アンインストールの手順はZIP内のREADMEに含まれます。
