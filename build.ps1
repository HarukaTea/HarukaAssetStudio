$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging/TerminalAssets.ps1')
Push-Location -LiteralPath $PSScriptRoot
try {
    $framework = 'net11.0-windows'
    $projects = 'HarukaStudio.CLI', 'HarukaStudio.GUI', 'HarukaStudio.GUI-Web'
    $dist = Join-Path $PSScriptRoot 'dist'
    $package = Join-Path $dist $framework
    $packageBin = Join-Path $package 'bin'

    dotnet build HarukaStudio.Patcher -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Patcher build failed' }
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher/bin/Release/net11.0/HarukaStudio.Patcher.exe'

    foreach ($project in $projects) {
        $published = Join-Path $project "bin/Release/$framework/publish"
        dotnet publish $project -c Release --self-contained false -o $published
        if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
    }

    foreach ($dir in $dist, $package) {
        if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to replace a linked output directory: $dir"
        }
    }
    if (Test-Path -LiteralPath $package) {
        if ((Resolve-Path -LiteralPath $package).Path -ne [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'dist/net11.0-windows'))) {
            throw "Unexpected output directory: $package"
        }
        if (Get-ChildItem -LiteralPath $package -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1) {
            throw "Refusing to replace a package containing linked files or directories: $package"
        }
        Remove-Item -LiteralPath $package -Recurse -Force
    }
    New-Item -ItemType Directory -Path $packageBin -Force | Out-Null

    foreach ($project in $projects) {
        $published = Join-Path $project "bin/Release/$framework/publish"
        Get-ChildItem -LiteralPath $published -Force |
            Where-Object { -not $_.PSIsContainer -or (Get-ChildItem -LiteralPath $_.FullName -Force | Select-Object -First 1) } |
            Copy-Item -Destination $packageBin -Recurse -Force
    }
    foreach ($project in $projects) {
        $launcher = Join-Path $package "$project.exe"
        Move-Item -LiteralPath (Join-Path $packageBin "$project.exe") -Destination $launcher
        & $patcher $launcher -d bin
        if ($LASTEXITCODE -ne 0) { throw "$project launcher patch failed" }
    }
    Move-Item -LiteralPath (Join-Path $packageBin 'HarukaStudio.Terminal.cmd') -Destination $package
    Move-Item -LiteralPath (Join-Path $packageBin 'LICENSE') -Destination $package
    Copy-WezTermPackage $package (Join-Path $dist 'cli-dependencies')
    Copy-Item -LiteralPath 'HarukaStudio.CLI/HarukaStudio.WezTerm.lua' -Destination $package
    Write-Host "Built $package" -ForegroundColor Green
} finally {
    Pop-Location
}
