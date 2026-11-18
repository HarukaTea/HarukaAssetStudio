[CmdletBinding()]
param(
    [ValidatePattern('^net11\.0-windows(?:-[a-z0-9]+)*$')]
    [string]$OutputName = 'net11.0-windows'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging/TerminalAssets.ps1')
Push-Location -LiteralPath $PSScriptRoot
$dist = Join-Path $PSScriptRoot 'dist'
$work = Join-Path $dist ("net-build-" + [guid]::NewGuid().ToString('N'))
try {
    $framework = 'net11.0-windows'
    $projects = 'HarukaStudio.CLI', 'HarukaStudio.GUI', 'HarukaStudio.GUI-Web'
    $output = Join-Path $dist $OutputName
    $package = Join-Path $work $framework
    $packageBin = Join-Path $package 'bin'

    foreach ($dir in $dist, $output) {
        if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to replace a linked output directory: $dir"
        }
    }
    if ($OutputName -ne $framework -and (Test-Path -LiteralPath $output)) {
        throw "Output already exists: $output"
    }
    New-Item -ItemType Directory -Path $work, $packageBin -Force | Out-Null

    dotnet build HarukaStudio.Patcher -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Patcher build failed' }
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher/bin/Release/net11.0/HarukaStudio.Patcher.exe'

    foreach ($project in $projects) {
        $published = Join-Path $work $project
        dotnet publish $project -c Release --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $published
        if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
        Get-ChildItem -LiteralPath $published -Force |
            Where-Object { $_.Extension -ne '.pdb' -and $_.Name -notin 'Microsoft.Web.WebView2.Core.xml', 'Microsoft.Web.WebView2.WinForms.xml' } |
            Copy-Item -Destination $packageBin -Recurse -Force
    }

    $loader = Join-Path $packageBin 'WebView2Loader.dll'
    $runtimeLoader = Join-Path $packageBin 'runtimes/win-x64/native/WebView2Loader.dll'
    # The published manifests resolve WebView2Loader.dll from the bin directory.
    if ((Test-Path -LiteralPath $loader) -and (Test-Path -LiteralPath $runtimeLoader) -and
        (Get-FileHash -LiteralPath $loader).Hash -eq (Get-FileHash -LiteralPath $runtimeLoader).Hash) {
        Remove-Item -LiteralPath $runtimeLoader
    }

    foreach ($project in $projects) {
        $launcher = Join-Path $package "$project.exe"
        Move-Item -LiteralPath (Join-Path $packageBin "$project.exe") -Destination $launcher
        & $patcher $launcher -d bin
        if ($LASTEXITCODE -ne 0) { throw "$project launcher patch failed" }
    }
    Move-Item -LiteralPath (Join-Path $packageBin 'HarukaStudio.Terminal.cmd') -Destination $package
    Move-Item -LiteralPath (Join-Path $packageBin 'LICENSE') -Destination $package
    $downloads = Join-Path $dist 'cli-dependencies'
    $cli = Join-Path $PSScriptRoot 'HarukaStudio.CLI'
    Copy-AlacrittyPackage $package $downloads $cli
    Copy-CliPromptPackage $package $downloads $cli -Compact
    $zip = Join-Path $work "$OutputName.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $compression = [IO.Compression.CompressionLevel]::Optimal
    if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
        $compression = [IO.Compression.CompressionLevel]::SmallestSize
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, $compression, $true)

    if (Test-Path -LiteralPath $output) {
        if ($OutputName -ne $framework -or (Resolve-Path -LiteralPath $output).Path -ne [IO.Path]::GetFullPath((Join-Path $dist $framework)) -or
            ((Get-Item -LiteralPath $output -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $output -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
            throw "Refusing to replace unexpected output: $output"
        }
        Remove-Item -LiteralPath $output -Recurse -Force
    }
    Move-Item -LiteralPath $package -Destination $output
    Move-Item -LiteralPath $zip -Destination (Join-Path $dist "$OutputName.zip") -Force
    Write-Host "Built $output and $output.zip" -ForegroundColor Green
} finally {
    $workItem = Get-Item -LiteralPath $work -ErrorAction SilentlyContinue
    if ($workItem -and $workItem.Parent.FullName -eq (Resolve-Path -LiteralPath $dist).Path -and
        $workItem.Name -match '^net-build-[0-9a-f]{32}$' -and
        !($workItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $workItem.FullName -Recurse -Force
    }
    Pop-Location
}
