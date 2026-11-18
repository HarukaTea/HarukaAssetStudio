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

function Copy-WezTermPackage($PackageDirectory, $CacheDirectory) {
    $version = '20240203-110809-5046fc22'
    $asset = "WezTerm-windows-$version.zip"
    $release = "https://github.com/wezterm/wezterm/releases/download/$version"
    $source = "https://raw.githubusercontent.com/wezterm/wezterm/$version"
    $zip = Get-VerifiedReleaseFile $asset "$release/$asset" '57E5D03B585303D81E8B8E96D1230362852EB39ACA92B3B29C7A42CFB82F9AC4' $CacheDirectory
    $license = Get-VerifiedReleaseFile "wezterm-$version-LICENSE.md" "$source/LICENSE.md" '37DB33BBBD7348969EDA397B89A16F252D56C1CA7481B6CCAF56CCDCBAB5DCCA' $CacheDirectory
    $fontLicense = Get-VerifiedReleaseFile 'wezterm-OFL.txt' "$source/assets/fonts/LICENSE_OFL.txt" '6A73F9541C2DE74158C0E7CF6B0A58EF774F5A780BF191F2D7EC9CC53EFE2BF2' $CacheDirectory

    $target = Join-Path $PackageDirectory 'terminal/wezterm'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    tar.exe -xf $zip -C $target --strip-components=1 '--exclude=*.pdb'
    if ($LASTEXITCODE -ne 0) { throw 'WezTerm extraction failed' }

    Copy-Item -LiteralPath $license -Destination (Join-Path $target 'LICENSE.md')
    Copy-Item -LiteralPath $fontLicense -Destination (Join-Path $target 'LICENSE-OFL.txt')
}
