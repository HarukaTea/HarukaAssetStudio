[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,48}$')][string]$ReleaseFolder
)

$ErrorActionPreference = 'Stop'

function Get-VerifiedReleaseFile($FileName, $Uri, $Sha256, $CacheDirectory) {
    $cached = Join-Path $CacheDirectory $FileName
    if (Test-Path -LiteralPath $cached) {
        if ((Get-FileHash -LiteralPath $cached).Hash -ne $Sha256) {
            throw "SHA-256 mismatch: $cached"
        }
        return $cached
    }

    New-Item -ItemType Directory -Path $CacheDirectory -Force | Out-Null
    $download = "$cached.$([guid]::NewGuid().ToString('N')).partial"
    try {
        Invoke-WebRequest -Uri $Uri -OutFile $download
        if ((Get-FileHash -LiteralPath $download).Hash -ne $Sha256) {
            throw "SHA-256 mismatch: $FileName"
        }
        Move-Item -LiteralPath $download -Destination $cached -Force
    } finally {
        if (Test-Path -LiteralPath $download) {
            Remove-Item -LiteralPath $download
        }
    }
    return $cached
}

function Copy-AlacrittyPackage($PackageDirectory, $CacheDirectory, $CliDirectory) {
    $version = 'v0.17.0'
    $asset = "Alacritty-$version-portable.exe"
    $release = "https://github.com/alacritty/alacritty/releases/download/$version"
    $source = "https://raw.githubusercontent.com/alacritty/alacritty/$version"
    $exe = Get-VerifiedReleaseFile $asset "$release/$asset" '5AD70DDC5C2A2BFE84084A2C4C73558E9360914F035A902D7A69277BE7249F1F' $CacheDirectory
    $apache = Get-VerifiedReleaseFile "alacritty-$version-LICENSE-APACHE" "$source/LICENSE-APACHE" '8884289E3969C089CD556C53FA1D3F51D86B29E52A8C1D660A55CE8292986910' $CacheDirectory
    $mit = Get-VerifiedReleaseFile "alacritty-$version-LICENSE-MIT" "$source/LICENSE-MIT" '23F18E03DC49DF91622FE2A76176497404E46CED8A715D9D2B67A7446571CCA3' $CacheDirectory

    $target = Join-Path $PackageDirectory 'terminal/alacritty'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath $exe -Destination (Join-Path $target 'alacritty.exe')
    Copy-Item -LiteralPath $apache -Destination (Join-Path $target 'LICENSE-APACHE')
    Copy-Item -LiteralPath $mit -Destination (Join-Path $target 'LICENSE-MIT')
    Copy-Item -LiteralPath (Join-Path $CliDirectory 'WezTermTheme.LICENSE') -Destination (Join-Path $target 'THEME-LICENSE')
    Copy-Item -LiteralPath (Join-Path $CliDirectory 'HarukaStudio.Alacritty.toml') -Destination $PackageDirectory
}

function Copy-CliPromptPackage($PackageDirectory, $CacheDirectory, $CliDirectory, [switch]$Compact) {
    $terminal = Join-Path $PackageDirectory 'terminal'
    $sources = Join-Path $PackageDirectory 'sources'
    New-Item -ItemType Directory -Path $sources -Force | Out-Null

    $clinkVersion = '1.9.36'
    $clinkName = "clink.$clinkVersion.af9152.zip"
    $clinkRelease = "https://github.com/chrisant996/clink/releases/download/v$clinkVersion"
    $clinkZip = Get-VerifiedReleaseFile $clinkName "$clinkRelease/$clinkName" '1EB57B2511CDC6B97B002F198FEA8596F28C445EAAFA4507C2215A53261357C9' $CacheDirectory
    $clinkSource = Get-VerifiedReleaseFile "clink-$clinkVersion-source.tar.gz" "https://codeload.github.com/chrisant996/clink/tar.gz/refs/tags/v$clinkVersion" 'B03CA92435501B756F617B50FB6FB49CB16BBD291E71E39B1F37C72CAF08714A' $CacheDirectory
    $clink = Join-Path $terminal 'clink'
    $exclude = @('--exclude=themes/starship.clinkprompt')
    if ($Compact) {
        $exclude += '--exclude=clink_arm64.exe', '--exclude=clink_dll_arm64.dll', '--exclude=clink_x86.exe', '--exclude=clink_dll_x86.dll'
    }
    New-Item -ItemType Directory -Path $clink -Force | Out-Null
    tar.exe -xf $clinkZip -C $clink @exclude
    if ($LASTEXITCODE -ne 0) { throw 'Clink extraction failed' }

    if ($Compact) {
        $sourceArchive = Join-Path $sources "clink-$clinkVersion-source.tar.xz"
        tar.exe -cJf $sourceArchive --options 'xz:compression-level=9' ('@' + $clinkSource)
        if ($LASTEXITCODE -ne 0) { throw 'Clink source compression failed' }
    } else {
        Copy-Item -LiteralPath $clinkSource -Destination $sources
    }

    $fontVersion = 'v3.5.1'
    $fontZip = Get-VerifiedReleaseFile "JetBrainsMono-$fontVersion.zip" "https://github.com/ryanoasis/nerd-fonts/releases/download/$fontVersion/JetBrainsMono.zip" 'FAB782A66F7D3019DA64F6572DB9FC5D3A4BCB19F9FA13E2D8A62E3693D6396E' $CacheDirectory
    $fonts = Join-Path $terminal 'fonts'
    New-Item -ItemType Directory -Path $fonts -Force | Out-Null
    tar.exe -xf $fontZip -C $fonts JetBrainsMonoNerdFont-Medium.ttf JetBrainsMonoNerdFont-Bold.ttf OFL.txt README.md
    if ($LASTEXITCODE -ne 0) { throw 'JetBrainsMono Nerd Font extraction failed' }
}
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

    dotnet build HarukaStudio.Patcher -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Patcher build failed' }
    $patcher = Join-Path $PSScriptRoot 'HarukaStudio.Patcher/bin/Release/net11.0/HarukaStudio.Patcher.exe'

    foreach ($project in $projects) {
        $published = Join-Path $work $project
        dotnet publish $project -c Release --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $published
        if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
        Get-ChildItem -LiteralPath $published -Force |
            Where-Object { $_.Extension -ne '.pdb' -and $_.Name -notmatch '^Microsoft\.Web\.WebView2\..*\.xml$' } |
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
    Move-Item -LiteralPath (Join-Path $package 'HarukaStudio.Desktop.exe') -Destination (Join-Path $package 'HarukaStudio.exe')
    Move-Item -LiteralPath (Join-Path $packageBin 'HarukaStudio.Terminal.cmd') -Destination $package
    Move-Item -LiteralPath (Join-Path $packageBin 'LICENSE') -Destination $package
    $downloads = Join-Path $packaging 'cli-dependencies'
    $cli = Join-Path $PSScriptRoot 'HarukaStudio.CLI'
    Copy-AlacrittyPackage $package $downloads $cli
    Copy-CliPromptPackage $package $downloads $cli -Compact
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
                if ($item.PSIsContainer) {
                    if (!(Test-Path -LiteralPath $target)) { [IO.Directory]::CreateDirectory($target) | Out-Null }
                    continue
                }
                $entry = if ($oldZip) { $oldZip.GetEntry("$framework/$relative") }
                if ($relative -like 'bin/TextMap/CHS/*.json') {
                    if ($stockTextMaps.ContainsKey($relative) -and (Get-FileHash -LiteralPath $item.FullName).Hash -eq $stockTextMaps[$relative]) { continue }
                } elseif ($relative -eq 'HarukaStudio.Alacritty.toml') {
                    # This configuration is explicitly editable. Upgrade the stock copy,
                    # but keep an edited copy (and conservatively keep it without a ZIP).
                    if ($entry) {
                        $stream = $entry.Open()
                        try { $stockHash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
                        if ($stockHash -eq (Get-FileHash -LiteralPath $item.FullName).Hash) { continue }
                    }
                } elseif ($entry -or (Test-Path -LiteralPath $target) -or
                    $relative -match '^(bin/)?HarukaStudio\.GUI(-Web)?\.(exe|dll|dll\.config|deps\.json|runtimeconfig\.json)$' -or
                    $relative -match '^bin/Microsoft\.Web\.WebView2\.WinForms\.' -or
                    $relative -match '^bin/(OpenTK\.|glfw3\.dll$)' -or
                    (!$oldZip -and $relative -match '^bin/web/assets/[^/]+-[\w-]{8}\.(js|css)$')) {
                    continue
                }
                [IO.File]::Copy($item.FullName, $target, $true)
            }
        } finally {
            if ($oldZip) { $oldZip.Dispose() }
        }
    }

    # Rename on the same volume; keep both old outputs available for rollback.
    $installed = $false
    try {
        if ([IO.Directory]::Exists($output)) { [IO.Directory]::Move($output, $previous) }
        if ([IO.File]::Exists($outputZip)) { [IO.File]::Move($outputZip, $previousZip) }
        [IO.Directory]::Move($package, $output)
        $installed = $true
        [IO.File]::Move($zip, $outputZip)
        $releaseInstalled = $true
    } catch {
        if ($installed) { [IO.Directory]::Move($output, $package) }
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
