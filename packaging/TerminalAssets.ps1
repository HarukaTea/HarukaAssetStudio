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
