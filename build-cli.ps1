$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'packaging/TerminalAssets.ps1')

$name = 'HarukaStudio.CLI-win-x64'
$dist = Join-Path $PSScriptRoot 'dist'
$downloads = Join-Path $dist 'cli-dependencies'
$work = Join-Path $dist ("cli-build-" + [guid]::NewGuid().ToString('N'))
$package = Join-Path $work $name
$bin = Join-Path $package 'bin'
$terminal = Join-Path $package 'terminal'
$cli = Join-Path $PSScriptRoot 'HarukaStudio.CLI'

New-Item -ItemType Directory -Path $downloads, $work -Force | Out-Null
try {
    $clinkVersion = '1.9.36'
    $clinkZipName = "clink.$clinkVersion.af9152.zip"
    $clinkRelease = "https://github.com/chrisant996/clink/releases/download/v$clinkVersion"
    $clinkZip = Get-VerifiedReleaseFile $clinkZipName "$clinkRelease/$clinkZipName" '1EB57B2511CDC6B97B002F198FEA8596F28C445EAAFA4507C2215A53261357C9' $downloads
    $clinkSource = Get-VerifiedReleaseFile "clink-$clinkVersion-source.tar.gz" "https://codeload.github.com/chrisant996/clink/tar.gz/refs/tags/v$clinkVersion" 'B03CA92435501B756F617B50FB6FB49CB16BBD291E71E39B1F37C72CAF08714A' $downloads

    dotnet publish $cli -c Release -r win-x64 --self-contained true -p:DebugType=None -o $bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed' }

    foreach ($file in 'HarukaStudio.CLI.exe', 'HarukaStudio.Terminal.cmd', 'LICENSE') {
        Move-Item -LiteralPath (Join-Path $bin $file) -Destination $package
    }
    $launcher = Join-Path $package 'HarukaStudio.CLI.exe'
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher'
    dotnet run --project $patcher -c Release -- $launcher -d bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI launcher patch failed' }

    $sources = Join-Path $package 'sources'
    $runtimeNotices = Join-Path $terminal 'dotnet-notices'
    New-Item -ItemType Directory -Path $sources, $runtimeNotices -Force | Out-Null
    Copy-WezTermPackage $package $downloads
    Expand-Archive -LiteralPath $clinkZip -DestinationPath (Join-Path $terminal 'clink')
    Copy-Item -LiteralPath $clinkSource -Destination $sources

    $deps = Get-Content -Raw -LiteralPath (Join-Path $bin 'HarukaStudio.CLI.deps.json') | ConvertFrom-Json
    $runtime = $deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/*' }
    $runtimeVersion = ($runtime -split '/')[1]
    $assets = Get-Content -Raw -LiteralPath (Join-Path $cli 'obj/project.assets.json') | ConvertFrom-Json
    $runtimePack = $assets.packageFolders.PSObject.Properties.Name |
        ForEach-Object { Join-Path $_ "microsoft.netcore.app.runtime.win-x64/$runtimeVersion" } |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'LICENSE.TXT') } |
        Select-Object -First 1
    if (!$runtimePack) { throw 'The .NET runtime license directory was not found.' }
    foreach ($file in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') {
        Copy-Item -LiteralPath (Join-Path $runtimePack $file) -Destination $runtimeNotices
    }

    Copy-Item -LiteralPath (Join-Path $cli 'HarukaStudio.WezTerm.lua') -Destination $package
    Copy-Item -LiteralPath (Join-Path $cli 'Portable-README.txt') -Destination (Join-Path $package 'README.txt')
    $zip = Join-Path $work "$name.zip"
    Compress-Archive -LiteralPath $package -DestinationPath $zip
    $output = Join-Path $dist "$name.zip"
    Move-Item -LiteralPath $zip -Destination $output -Force
    Write-Host "Built $output" -ForegroundColor Green
} finally {
    $workItem = Get-Item -LiteralPath $work
    if ($workItem.Parent.FullName -eq (Resolve-Path -LiteralPath $dist).Path -and
        $workItem.Name -match '^cli-build-[0-9a-f]{32}$' -and
        !($workItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $workItem.FullName -Recurse -Force
    }
}
