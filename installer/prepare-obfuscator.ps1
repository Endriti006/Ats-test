$ErrorActionPreference = 'Stop'

$version = '1.6.0'
$asset = "https://github.com/mkaring/ConfuserEx/releases/download/v$version/ConfuserEx-CLI.zip"
$tools = Join-Path $PSScriptRoot 'tools'
$toolDirectory = Join-Path $tools 'ConfuserEx'
$work = Join-Path ([IO.Path]::GetTempPath()) ("hooligans-confuserex-" + [guid]::NewGuid().ToString('N'))
$archive = Join-Path $work 'confuserex.zip'
$extract = Join-Path $work 'extract'

try {
    New-Item -ItemType Directory -Path $extract -Force | Out-Null
    Invoke-WebRequest -Uri $asset -OutFile $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $extract
    if (-not (Test-Path -LiteralPath (Join-Path $extract 'Confuser.CLI.exe'))) {
        throw 'The downloaded archive does not contain Confuser.CLI.exe.'
    }

    New-Item -ItemType Directory -Path $tools -Force | Out-Null
    if (Test-Path -LiteralPath $toolDirectory) {
        Remove-Item -LiteralPath $toolDirectory -Recurse -Force
    }
    Move-Item -LiteralPath $extract -Destination $toolDirectory
    Write-Host "Prepared ConfuserEx $version."
} finally {
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
