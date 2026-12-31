[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,48}$')][string]$ReleaseFolder
)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
$dist = Join-Path $PSScriptRoot 'dist'
if ($ReleaseFolder) {
    if ((Get-Item -LiteralPath $dist -Force -ErrorAction SilentlyContinue).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing to publish through a linked distribution directory: $dist"
    }
    $dist = Join-Path $dist $ReleaseFolder
}
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$packaging = Join-Path $artifacts 'packaging'
$work = Join-Path $packaging ("net-build-" + [guid]::NewGuid().ToString('N'))
$previous = Join-Path $work 'previous'
$previousZip = Join-Path $work 'previous.zip'
$lock = $null
$releaseInstalled = $false
try {
    $framework = 'net11.0-windows'
    $projects = 'HarukaStudio.CLI', 'HarukaStudio.Desktop'
    $output = Join-Path $dist $framework
    $outputZip = "$output.zip"
    $package = Join-Path $work $framework
    $packageBin = Join-Path $package 'bin'

    foreach ($dir in $artifacts, $packaging, $dist, $output, $outputZip) {
        if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to replace a linked output directory: $dir"
        }
    }
    New-Item -ItemType Directory -Path $dist, $packaging -Force | Out-Null
    $lock = [IO.File]::Open((Join-Path $packaging 'desktop.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    New-Item -ItemType Directory -Path $packageBin -Force | Out-Null

    dotnet build HarukaStudio.Patcher -c Release -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Patcher build failed' }
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher/bin/Release/net11.0/HarukaStudio.Patcher.exe'

    foreach ($project in $projects) {
        $published = Join-Path $work $project
        dotnet publish $project -c Release --self-contained false -p:DebugType=None -p:DebugSymbols=false -p:AllowedReferenceRelatedFileExtensions=none -o $published
        if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
        Get-ChildItem -LiteralPath $published -Force |
            Copy-Item -Destination $packageBin -Recurse -Force
    }

    # Strip debug symbols, XML docs, source maps, and unused Mono.Cecil debug symbol readers recursively.
    Get-ChildItem -LiteralPath $packageBin -Recurse -File -Force |
        Where-Object {
            $_.Extension -in '.pdb', '.xml', '.map', '.iobj', '.ipdb', '.lib', '.exp' -or
            $_.Name -in 'Mono.Cecil.Pdb.dll', 'Mono.Cecil.Mdb.dll'
        } |
        Remove-Item -Force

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
    Move-Item -LiteralPath (Join-Path $package 'HarukaStudio.Desktop.exe') -Destination (Join-Path $package 'HarukaStudio.exe')
    Move-Item -LiteralPath (Join-Path $packageBin 'HarukaStudio.Terminal.cmd') -Destination $package
    Move-Item -LiteralPath (Join-Path $packageBin 'LICENSE') -Destination $package
    $zip = Join-Path $work "$framework.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $compression = [IO.Compression.CompressionLevel]::Optimal
    if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
        $compression = [IO.Compression.CompressionLevel]::SmallestSize
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $zip, $compression, $true)

    if (Test-Path -LiteralPath $output -PathType Container) {
        if ((Resolve-Path -LiteralPath $output).Path -ne [IO.Path]::GetFullPath((Join-Path $dist $framework)) -or
            (Get-ChildItem -LiteralPath $output -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
            throw "Refusing to replace a linked release: $output"
        }
        # The old ZIP lists files owned by the previous release. Carry local additions
        # into the runnable directory only, after sealing the new distribution ZIP.
        $oldZip = if (Test-Path -LiteralPath $outputZip) { [IO.Compression.ZipFile]::OpenRead($outputZip) }
        # Recognize the two former stock dictionaries even when the old ZIP is gone.
        $stockTextMaps = @{
            'bin/TextMap/CHS/Dimbreath-7.2.0-TextMapCHS.json' = '6AA5B3F13590F8448C5DB531E18376A92C4255224CBE8A0A1B980878EBEB9FD0'
            'bin/TextMap/CHS/Dimbreath-7.2.0-TextMap_MediumCHS.json' = '8F611ECC6EE0954ED04598E31CCC4DA867782B57AE1CEAC0AB968B86EE7F6F7B'
        }
        try {
            foreach ($item in Get-ChildItem -LiteralPath $output -Recurse -Force) {
                $relative = $item.FullName.Substring($output.Length + 1).Replace('\', '/')
                $target = Join-Path $package $relative
                if ($relative -match '^(HarukaStudio\.Alacritty\.toml|terminal(/.*)?|sources(/clink-[^/]+)?)$') {
                    continue
                }
                if ($item.PSIsContainer) {
                    if (!(Test-Path -LiteralPath $target)) { [IO.Directory]::CreateDirectory($target) | Out-Null }
                    continue
                }
                $entry = if ($oldZip) { $oldZip.GetEntry("$framework/$relative") }
                # Local AssetMaps and exported lists also use .map and .xml. Only discard
                # known web source maps and assembly documentation when carrying files over.
                if ($relative -like 'bin/TextMap/CHS/*.json') {
                    if ($stockTextMaps.ContainsKey($relative) -and (Get-FileHash -LiteralPath $item.FullName).Hash -eq $stockTextMaps[$relative]) { continue }
                } elseif ($entry -or (Test-Path -LiteralPath $target) -or
                    $relative -match '^(bin/)?HarukaStudio\.GUI(-Web)?\.(exe|dll|dll\.config|deps\.json|runtimeconfig\.json)$' -or
                    $relative -match '^bin/Microsoft\.Web\.WebView2\.WinForms\.' -or
                    $relative -match '^bin/(OpenTK\.|glfw3\.dll$)' -or
                    $relative -match '^bin/Mono\.Cecil\.(Pdb|Mdb)\.dll$' -or
                    $relative -match '^bin/.*\.(pdb|iobj|ipdb|lib|exp)$' -or
                    $relative -match '^bin/web/.*\.(js|css)\.map$' -or
                    ($relative -match '^bin/[^/]+\.xml$' -and
                        (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($target, '.dll')) -PathType Leaf)) -or
                    (!$oldZip -and $relative -match '^bin/web/assets/[^/]+-[\w-]{8}\.(js|css)$')) {
                    continue
                }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                [IO.File]::Copy($item.FullName, $target, $true)
            }
        } finally {
            if ($oldZip) { $oldZip.Dispose() }
        }
    }

    # Rename on the same volume; keep both old outputs available for rollback.
    # If a directory handle (e.g. IDE watcher / Explorer / shell CWD) blocks Directory.Move on $output,
    # fall back to mirroring $package into $output in place (already merged with preserved local files).
    $installed = $false
    $movedOutput = $false
    try {
        if ([IO.Directory]::Exists($output)) {
            try {
                [IO.Directory]::Move($output, $previous)
                $movedOutput = $true
            } catch [IO.IOException], [UnauthorizedAccessException] {
                Write-Warning "Directory rename blocked on '$output' ($($_.Exception.Message)); falling back to in-place sync."
                & robocopy $package $output /MIR /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
                if ($LASTEXITCODE -ge 8) {
                    throw "Failed to sync '$output' in place (files may be in use; robocopy exit code $LASTEXITCODE)."
                }
                $installed = $true
            }
        }
        if ([IO.File]::Exists($outputZip)) { [IO.File]::Move($outputZip, $previousZip) }
        if (!$installed) {
            [IO.Directory]::Move($package, $output)
            $installed = $true
        }
        [IO.File]::Move($zip, $outputZip)
        $releaseInstalled = $true
    } catch {
        if ($installed -and $movedOutput) { [IO.Directory]::Move($output, $package) }
        if ([IO.Directory]::Exists($previous)) { [IO.Directory]::Move($previous, $output) }
        if ([IO.File]::Exists($previousZip)) { [IO.File]::Move($previousZip, $outputZip) }
        throw
    }
    Write-Host "Built $output and $output.zip" -ForegroundColor Green
} finally {
    $workItem = Get-Item -LiteralPath $work -ErrorAction SilentlyContinue
    if ($workItem -and $workItem.Parent.FullName -eq (Resolve-Path -LiteralPath $packaging).Path -and
        $workItem.Name -match '^net-build-[0-9a-f]{32}$' -and
        !($workItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        ($releaseInstalled -or (!(Test-Path -LiteralPath $previous) -and !(Test-Path -LiteralPath $previousZip)))) {
        Remove-Item -LiteralPath $workItem.FullName -Recurse -Force
    }
    if ($lock) { $lock.Dispose() }
    Pop-Location
}
