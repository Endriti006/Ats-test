$ErrorActionPreference = 'Stop'

$version = '5.4.23.3'
$asset = "https://github.com/BepInEx/BepInEx/releases/download/v$version/BepInEx_win_x86_$version.zip"
$redist = Join-Path $PSScriptRoot 'redist'
$work = Join-Path ([IO.Path]::GetTempPath()) ("hooligans-bepinex-" + [guid]::NewGuid().ToString('N'))
$archive = Join-Path $work 'bepinex.zip'
$extract = Join-Path $work 'extract'

try {
    New-Item -ItemType Directory -Path $extract -Force | Out-Null
    Invoke-WebRequest -Uri $asset -OutFile $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $extract
    if (-not (Test-Path -LiteralPath (Join-Path $extract 'BepInEx\core\BepInEx.dll'))) {
        throw 'The downloaded archive does not contain the expected BepInEx core assembly.'
    }

    if (Test-Path -LiteralPath $redist) {
        Remove-Item -LiteralPath $redist -Recurse -Force
    }
    New-Item -ItemType Directory -Path $redist -Force | Out-Null
    Copy-Item -Path (Join-Path $extract '*') -Destination $redist -Recurse -Force
    Write-Host "Prepared BepInEx $version (Windows x86) from the official release."
} finally {
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
