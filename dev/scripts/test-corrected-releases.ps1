[CmdletBinding()]
param([string]$HostRoot, [switch]$Package)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$projectRelative = 'src/ChulipVideo/ChulipVideo.csproj'
$definitionPath = Join-Path $root 'tool.json'
$definition = Get-Content -LiteralPath $definitionPath -Raw | ConvertFrom-Json
$projectPath = Join-Path $root $projectRelative
$originalHashes = @((Get-FileHash $projectPath).Hash, (Get-FileHash $definitionPath).Hash)
$run = Join-Path $root ("dev/history/v$($definition.version)/logs/correction-" + [guid]::NewGuid().ToString('N'))
$source = Join-Path $run 'source'
New-Item -ItemType Directory -Path $source | Out-Null

function Assert-Condition([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

# 追跡済みファイルと今回の新しい試験だけをコピーする。利用者の設定や配布物は使わない。
$files = @(git -C $root ls-files)
if ($LASTEXITCODE -ne 0) { throw '隔離するソース一覧を取得できません。' }
$files += @('tests/ChulipVideo.Tests/ReleaseVersionTests.cs')
foreach ($relative in $files | Select-Object -Unique) {
    $destination = Join-Path $source $relative
    New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
    if ($relative -eq 'README.md') {
        $readme = (git -C $root show HEAD:README.md) -join "`n"
        [IO.File]::WriteAllText($destination, $readme, [Text.UTF8Encoding]::new($false))
    } else { Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $destination }
}
$sourceDirectory = $source
$source = Join-Path $root ('artifacts/c-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Split-Path $source -Parent) -Force | Out-Null
# SDKが参照するパスを短くし、実体は版別logs内に保持する。
New-Item -ItemType Junction -Path $source -Target $sourceDirectory | Out-Null
$fixtureProject = Join-Path $source $projectRelative
$fixtureDefinition = Join-Path $source 'tool.json'
$series = ([version]$definition.version).ToString(3)
$versions = @($series, "$series.1", "$series.10")
$data = Join-Path $run 'data'
$results = @()

if ($HostRoot) {
    $HostRoot = (Resolve-Path -LiteralPath $HostRoot).Path
    . (Join-Path $HostRoot 'dev/scripts/distribution-products.ps1')
    $identity = Get-DistributionProduct 'ChulipVideo'
    Assert-Condition ($identity.AppId -eq $definition.appId -and $identity.Repository -eq 'ChulipVideo-CSharp') '親の製品識別と一致しません。'
    $inno = Get-Content -LiteralPath (Join-Path $HostRoot 'installers/product.iss') -Raw
    Assert-Condition ($inno.Contains('AppId={#ProductAppId}') -and $inno.Contains('AppVersion={#ProductVersion}')) '導入登録への製品ID・版の引継ぎを確認できません。'
    Assert-Condition (!$inno.Contains('[UninstallDelete]') -and !$inno.Contains('[InstallDelete]')) '削除対象の設定・履歴を確認してください。'
}

try {
    if ($Package) {
        $release = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' -TimeoutSec 30
        $runtime = [string]$release.'latest-runtime'
        Assert-Condition ($runtime -match '^10\.0\.\d+$') '公式の.NET 10ランタイム版を取得できません。'
        # Windows SDK参照とは分けて、隔離コピーの.NET実行用パックだけを指定する。
        [xml]$runtimeProject = Get-Content -LiteralPath $fixtureProject -Raw
        $frameworks = $runtimeProject.CreateElement('ItemGroup')
        foreach ($name in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App.WindowsForms')) {
            $reference = $runtimeProject.CreateElement('FrameworkReference')
            $reference.SetAttribute('Update', $name)
            $reference.SetAttribute('RuntimeFrameworkVersion', $runtime)
            [void]$frameworks.AppendChild($reference)
        }
        [void]$runtimeProject.Project.AppendChild($frameworks)
        $runtimeProject.Save($fixtureProject)
        "隔離ビルドのランタイム: $runtime" | Out-Host
    }
    foreach ($version in $versions) {
        [xml]$project = Get-Content -LiteralPath $fixtureProject -Raw
        $project.Project.PropertyGroup.Version = $version
        $project.Save($fixtureProject)
        $metadata = Get-Content -LiteralPath $fixtureDefinition -Raw | ConvertFrom-Json
        $metadata.version = $version
        $metadata | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $fixtureDefinition -Encoding utf8
        $build = Join-Path $run "build/$version"
        dotnet build (Join-Path $source 'tests/ChulipVideo.Tests/ChulipVideo.Tests.csproj') --artifacts-path $build "-p:Version=$version" --disable-build-servers -p:UseSharedCompilation=false -m:1 --nologo 2>&1 |
            Tee-Object -FilePath (Join-Path $run "build-$version.log") | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "隔離版のビルドに失敗しました: $version" }
        $tests = Join-Path $build 'bin/ChulipVideo.Tests/debug/ChulipVideo.Tests.dll'
        dotnet $tests --release-version $version $data 2>&1 | Tee-Object -FilePath (Join-Path $run "test-$version.log") | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "隔離版のCLI試験に失敗しました: $version" }
        $exe = Join-Path $build 'bin/ChulipVideo/debug/ChulipVideo.exe'
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        Assert-Condition ($info.ProductName -eq 'ChulipVideo') 'EXEの製品名が変わりました。'
        if ($HostRoot) {
            Assert-Condition ((Test-DistributionVersion $version) -and (Get-DistributionFileVersion $info) -eq $version) '親の導入版検出で第4成分が欠けています。'
        }
        $signature = (Get-AuthenticodeSignature -LiteralPath $exe).Status.ToString()
        Assert-Condition ($signature -eq 'NotSigned') '既存の未署名開発版と署名状態が異なります。'
        $results += [ordered]@{version=$version; fileVersion=$info.FileVersion; appId=$metadata.appId; signature=$signature; cli='passed'}

        if ($Package -and $version -ne $versions[2]) {
            $archive = & (Join-Path $source 'dev/scripts/package.ps1') -RepositoryUrl 'https://github.com/KotorinChunChun/ChulipVideo-CSharp'
            $manifest = Get-Content -LiteralPath (Join-Path $archive.RunDirectory 'package-manifest.json') -Raw | ConvertFrom-Json
            $payload = Get-Content -LiteralPath (Join-Path $archive.RunDirectory 'payload/tool.json') -Raw | ConvertFrom-Json
            Assert-Condition ($manifest.version -eq $version -and $payload.version -eq $version -and $payload.appId -eq $definition.appId) 'ZIPの版または製品IDが一致しません。'
            Assert-Condition ($manifest.zip.name -eq "ChulipVideo-CSharp-v$version-win-x64.zip") 'ZIP名に訂正版の全成分がありません。'
            $notes = Get-Content -LiteralPath $archive.ReleaseNotes -Raw
            Assert-Condition ($notes.Contains("/blob/v$version/") -and $notes.Contains("v$version-win-x64.zip")) '公開原稿のタグまたは配布名が一致しません。'
            $results[-1]['package'] = Join-Path $sourceDirectory ([IO.Path]::GetRelativePath($source, $archive.RunDirectory))
            $results[-1]['includedFrameworks'] = $manifest.includedFrameworks
        }
    }
    # 既存試験入口の版検査も同じ対応範囲であることを確認する。
    foreach ($name in @('package.ps1', 'test.ps1', 'test-video-manual.ps1')) {
        $tokens = $null
        $errors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $source "dev/scripts/$name"), [ref]$tokens, [ref]$errors)
        Assert-Condition ($errors.Count -eq 0) "構文エラーがあります: $name"
        $patterns = @($ast.FindAll({param($node) $node -is [Management.Automation.Language.StringConstantExpressionAst] -and $node.Value.StartsWith('^\d+\.\d+\.\d+')}, $true))
        Assert-Condition ($patterns.Count -eq 1) "版の検査式を特定できません: $name"
        foreach ($version in $versions) { Assert-Condition ($version -match $patterns[0].Value) "訂正版を拒否します: $name" }
        foreach ($invalid in @("$series.0", "$series.1.1", 'v0.2.2', '0.2')) {
            Assert-Condition ($invalid -notmatch $patterns[0].Value) "不正な版を受け付けます: $name"
        }
    }
    $results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $run 'results.json') -Encoding utf8
    "訂正リリースの隔離試験成功: $run"
} finally {
    $link = Get-Item -LiteralPath $source -Force
    if ($link.LinkType -eq 'Junction' -and
        [IO.Path]::GetFullPath([string]$link.Target) -eq [IO.Path]::GetFullPath($sourceDirectory)) {
        Remove-Item -LiteralPath $source -Force
    }
    Assert-Condition ((Get-FileHash $projectPath).Hash -eq $originalHashes[0] -and (Get-FileHash $definitionPath).Hash -eq $originalHashes[1]) '現行版の定義が変更されています。'
}
