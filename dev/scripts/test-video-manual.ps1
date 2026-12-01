param(
    [string]$Ffmpeg,
    [string]$OperationRecorderDll,
    [string]$OperationRecorderTemplates,
    [string]$SpeechFixture,
    [string]$Server = 'http://127.0.0.1:8769',
    [string]$Model = 'whisper/base'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$project = Join-Path $root 'src/ChulipVideo/ChulipVideo.csproj'
$version = [string]([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:\.[1-9]\d*)?$') { throw '製品版を取得できません。' }
if (!$Ffmpeg) { $Ffmpeg = Join-Path $root '.local/ffmpeg.exe' }
$Ffmpeg = (Resolve-Path -LiteralPath $Ffmpeg).Path
$out = Join-Path $root ("dev/history/v$version/logs/video-manual-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$artifacts = Join-Path $root 'artifacts/tests'
dotnet build $project --artifacts-path $artifacts --nologo
if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
$dll = Join-Path $artifacts 'bin/ChulipVideo/debug/ChulipVideo.dll'
$inputVideo = Join-Path $out 'sample.mp4'
if ($SpeechFixture) { Copy-Item -LiteralPath $SpeechFixture -Destination $inputVideo }
else {
    & $Ffmpeg -hide_banner -loglevel error -nostdin -n -f lavfi -i 'color=c=blue:s=160x90:r=10:d=3' -c:v libx264 $inputVideo
    if ($LASTEXITCODE -ne 0) { throw '動画素材を作れません。' }
}
@'
timestamp frame x y click keys
0.5 5 20 25 None None
0.6 6 20 25 L-Click Ctrl,C
0.8 8 20 25 None Ctrl,C
1.0 10 20 25 None None
1.5 15 110 40 R-Click None
1.6 16 110 40 None None
'@ -replace ' ', "`t" | Set-Content -LiteralPath (Join-Path $out 'sample.tsv') -Encoding utf8

$base = @($dll, '--video-manual', '--video', $inputVideo, '--ffmpeg', $Ffmpeg, '--before', '0.2', '--after', '0.4')
function Read-FrameHashes($Folder) {
    $decoded = & $Ffmpeg -hide_banner -loglevel error -nostdin -i (Join-Path $Folder 'clips/0001.mp4') -f framemd5 pipe:1
    if ($LASTEXITCODE -ne 0) { throw '短い動画を再生できません。' }
    $decoded | Where-Object { $_ -match '^0,' }
}
function Write-Manual($Name, [string[]]$Options) {
    $folder = Join-Path $out $Name
    dotnet @base --output $folder @Options | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "動画マニュアルの出力に失敗しました: $Name" }
    $rows = @(Get-Content -LiteralPath (Join-Path $folder 'events.jsonl') | ForEach-Object { ConvertFrom-Json $_ })
    $session = Get-Content -LiteralPath (Join-Path $folder 'session.json') -Raw | ConvertFrom-Json
    if ($session.eventCount -ne 2 -or $rows.Count -ne 2 -or $rows[0].tMs -ne 600 -or $rows[1].tMs -ne 1500 -or
        $rows[0].kind -ne 'click' -or $rows[1].kind -ne 'rightclick') { throw '操作時刻または記録形式が一致しません。' }
    if ($rows[0].videoClip.sourceStartMs -ne 400 -or $rows[0].videoClip.sourceEndMs -ne 1200 -or
        $rows[0].before.offsetMs -ne -200 -or $rows[0].after.offsetMs -ne 500) { throw 'クリック前後の時刻が一致しません。' }
    foreach ($row in $rows) {
        if (!(Test-Path (Join-Path $folder $row.before.file)) -or !(Test-Path (Join-Path $folder $row.after.file))) {
            throw '前後の画像がありません。'
        }
    }
    if (@(Read-FrameHashes $folder).Count -ne 8) { throw '切り出した動画が8フレームではありません。' }
    return $folder
}
$plain = Write-Manual 'plain' @()
$click = Write-Manual 'click' @('--click-effects')
$keys = Write-Manual 'keys' @('--key-captions')
if (Test-Path (Join-Path $plain 'transcript.json')) { throw '明示選択していないのに文字起こしを出力しました。' }
$hashes = @($plain,$click,$keys | ForEach-Object { (Read-FrameHashes $_) -join "`n" } | Sort-Object -Unique)
if ($hashes.Count -ne 3) { throw 'クリック演出とキー字幕を個別に切り替えられません。' }
$saved = (Get-FileHash (Join-Path $plain 'events.jsonl')).Hash
dotnet @base --output $plain 2>&1 | Out-Host
if ($LASTEXITCODE -eq 0 -or $saved -ne (Get-FileHash (Join-Path $plain 'events.jsonl')).Hash) { throw '既存出力を保護できません。' }

$package = $plain
if ($SpeechFixture) {
    $package = Write-Manual 'speech' @('--transcribe','--server',$Server,'--model',$Model)
    $transcript = @(Get-Content -LiteralPath (Join-Path $package 'transcript.json') -Raw | ConvertFrom-Json)
    if (!$transcript.Count -or $transcript[0].endMs -le $transcript[0].startMs -or
        (Get-Content -LiteralPath (Join-Path $package 'manual.html') -Raw) -notmatch '保存ボタン') { throw '発言が動画マニュアルに反映されませんでした。' }
}
if ($OperationRecorderDll) {
    $report = Join-Path $out 'operation-recorder'
    New-Item -ItemType Directory -Path $report | Out-Null
    $argsForRecorder = @($OperationRecorderDll,'--export',$package,'--template','user','--format','md,html','--out',$report)
    if ($OperationRecorderTemplates) { $argsForRecorder += @('--template-dir',$OperationRecorderTemplates) }
    dotnet @argsForRecorder
    if ($LASTEXITCODE -ne 0) { throw 'OperationRecorderが生成した記録を読めません。' }
    $documents = @(Get-ChildItem -LiteralPath $report -File | Where-Object Extension -in '.md','.html')
    if ($documents.Count -ne 2) { throw 'OperationRecorderのMarkdownとHTMLがそろっていません。' }
    if ($SpeechFixture) {
        foreach ($document in $documents) {
            if ((Get-Content -LiteralPath $document.FullName -Raw) -notmatch '保存ボタン') { throw 'OperationRecorderの本文に認識文がありません。' }
        }
    }
}
"動画マニュアル試験成功: $out"
