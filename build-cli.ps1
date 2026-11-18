$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'packaging/TerminalAssets.ps1')

$name = 'HarukaStudio.CLI-win-x64'
$dist = Join-Path $PSScriptRoot 'dist'
$packaging = Join-Path $PSScriptRoot 'artifacts/packaging'
$downloads = Join-Path $packaging 'cli-dependencies'
$work = Join-Path $packaging ("cli-build-" + [guid]::NewGuid().ToString('N'))
$package = Join-Path $work $name
$bin = Join-Path $package 'bin'
$terminal = Join-Path $package 'terminal'
$cli = Join-Path $PSScriptRoot 'HarukaStudio.CLI'

New-Item -ItemType Directory -Path $dist, $downloads, $work -Force | Out-Null
try {
    dotnet publish $cli -c Release -r win-x64 --self-contained true -p:DebugType=None -o $bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed' }

    foreach ($file in 'HarukaStudio.CLI.exe', 'HarukaStudio.Terminal.cmd', 'LICENSE') {
        Move-Item -LiteralPath (Join-Path $bin $file) -Destination $package
    }
    $launcher = Join-Path $package 'HarukaStudio.CLI.exe'
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher'
    dotnet run --project $patcher -c Release -- $launcher -d bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI launcher patch failed' }

    $runtimeNotices = Join-Path $terminal 'dotnet-notices'
    New-Item -ItemType Directory -Path $runtimeNotices -Force | Out-Null
    Copy-AlacrittyPackage $package $downloads $cli
    Copy-CliPromptPackage $package $downloads $cli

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

    Copy-Item -LiteralPath (Join-Path $cli 'Portable-README.txt') -Destination (Join-Path $package 'README.txt')
    $zip = Join-Path $work "$name.zip"
    Compress-Archive -LiteralPath $package -DestinationPath $zip
    $output = Join-Path $dist "$name.zip"
    Move-Item -LiteralPath $zip -Destination $output -Force
    Write-Host "Built $output" -ForegroundColor Green
} finally {
    $workItem = Get-Item -LiteralPath $work
    if ($workItem.Parent.FullName -eq (Resolve-Path -LiteralPath $packaging).Path -and
        $workItem.Name -match '^cli-build-[0-9a-f]{32}$' -and
        !($workItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $workItem.FullName -Recurse -Force
    }
}
