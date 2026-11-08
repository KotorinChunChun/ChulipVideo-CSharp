# CLIでPNG・GIFを書き出す

`--export`を先頭に指定すると、画面を開かずに1ファイルを書き出す。通常の画面や管理起動とは独立して実行できる。アプリの保存済み設定・動画別設定・入力履歴TSVは読み書きせず、出力設定は既定値を使う。画面で保存したマスクや演出を適用する場合は、アプリの画面から書き出す。

PowerShell 7で開発版をビルドする。以下はWindowsでの例。FFmpegのパスと入力動画は手元のファイルを指定する。

```powershell
cd C:\develop\KotorinToys\tools\ChulipVideo
dotnet build src/ChulipVideo/ChulipVideo.csproj --artifacts-path artifacts/cli-export
$app = './artifacts/cli-export/bin/ChulipVideo/debug/ChulipVideo.dll'
$ffmpeg = (Resolve-Path -LiteralPath './.local/ffmpeg.exe').Path
dotnet $app --export --help
```

既存の回帰スクリプトで再現できる。前半が赤、後半が青の160×90、10fpsの合成動画を使い、出力のJSONと実ファイルをそれぞれ検査する。

```powershell
./dev/scripts/test.ps1 -Ffmpeg $ffmpeg
```

個別に再現する場合は、回帰スクリプトが作成した `dev/history/vX.Y.Z/logs/test-日時/` を `$run` に指定し、別の出力名を使う。

```powershell
$run = 'dev/history/vX.Y.Z/logs/test-日時'
$video = Join-Path $run '色変化 日本語.mp4'
$png = Join-Path $run '確認.png'
$gif = Join-Path $run '確認.gif'
dotnet $app --export png --video $video --at 1.25 --crop '8,10,48,32' --output $png --ffmpeg $ffmpeg
dotnet $app --export gif --video $video --start 0.95 --end 1.16 --crop '8,10,48,32' --output $gif --ffmpeg $ffmpeg
& $ffmpeg -hide_banner -loglevel error -i $gif -map 0:v:0 -f framemd5 pipe:1
```

- 時刻は小数点をピリオドで表す秒数。PNGは指定時刻に対応するフレームを1枚出力する。GIFの終了は含まず、開始・終了がフレームの途中なら既存の書き出し処理に従って区間を広げる。
- クロップは動画の表示座標で `X,Y,幅,高さ` の順に指定する。左上は `0,0`。動画外のクロップや不正な区間はエラーになる。
- 出力先の親フォルダーは事前に作成する。出力は拡張子が形式と一致する新規ファイルを指定する。既存ファイルは上書きしない。
- 成功時は終了コード0で、標準出力に `output`、`width`、`height`、`frameCount` を持つJSONを1行返す。失敗時は終了コード1で、理由を標準エラーに出す。出力の文字コードはUTF-8。
- サンプルの期待値はPNGが青い48×32の1枚、GIFが48×32の3フレーム。GIFのデコード結果では `#dimensions 0: 48x32` と、ストリーム0のデータ行3件を確認できる。
