param(
    [Parameter(Mandatory = $true)]
    [string]$HooligansBotPath,
    [Parameter(Mandatory = $true)]
    [string]$SkinPreviewPath
)

$ErrorActionPreference = 'Stop'
$dnlibPath = Join-Path $PSScriptRoot 'tools\ConfuserEx\dnlib.dll'
if (-not (Test-Path -LiteralPath $dnlibPath)) {
    throw "dnlib was not found at '$dnlibPath'."
}

Add-Type -Path $dnlibPath

function Assert-Methods {
    param(
        [dnlib.DotNet.ModuleDefMD]$Module,
        [string]$TypeName,
        [string[]]$ExpectedMethods
    )

    $type = $Module.GetTypes() |
        Where-Object { $_.FullName.ToString() -eq $TypeName } |
        Select-Object -First 1
    if ($null -eq $type) {
        throw "Required type '$TypeName' is missing from '$($Module.Name)'."
    }

    $methodNames = @($type.Methods | ForEach-Object { $_.Name.ToString() })
    foreach ($methodName in $ExpectedMethods) {
        if ($methodNames -notcontains $methodName) {
            throw "Required method '$TypeName.$methodName' was renamed or removed in '$($Module.Name)'."
        }
        Write-Output "PASS: $TypeName.$methodName is preserved in $($Module.Name)"
    }
}

function Assert-BepInPluginType {
    param(
        [dnlib.DotNet.ModuleDefMD]$Module,
        [string]$TypeName
    )

    $type = $Module.GetTypes() |
        Where-Object { $_.FullName.ToString() -eq $TypeName } |
        Select-Object -First 1
    if ($null -eq $type) {
        throw "BepInEx plugin type '$TypeName' is missing from '$($Module.Name)'."
    }

    $hasPluginAttribute = @($type.CustomAttributes | Where-Object {
        $_.AttributeType.FullName.ToString() -eq 'BepInEx.BepInPlugin'
    }).Count -gt 0
    if (-not $hasPluginAttribute) {
        throw "BepInEx plugin attribute is missing from '$TypeName' in '$($Module.Name)'."
    }

    Write-Output "PASS: $TypeName retains its BepInPlugin attribute in $($Module.Name)"
}

foreach ($path in @($HooligansBotPath, $SkinPreviewPath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Obfuscated assembly was not found at '$path'."
    }
}

$botModule = [dnlib.DotNet.ModuleDefMD]::Load((Resolve-Path -LiteralPath $HooligansBotPath).Path)
$skinModule = [dnlib.DotNet.ModuleDefMD]::Load((Resolve-Path -LiteralPath $SkinPreviewPath).Path)
try {
    Assert-BepInPluginType $botModule 'HooligansBot.Plugin'
    Assert-BepInPluginType $skinModule 'SkinPreviewPlugin'
    Assert-Methods $botModule 'HooligansBot.Plugin' @('Awake', 'OnDestroy')
    Assert-Methods $botModule 'HooligansBot.BotComponent' @('Awake', 'Update')
    Assert-Methods $skinModule 'SkinPreviewPlugin' @('Awake', 'OnDestroy', 'Update')
    Assert-Methods $skinModule 'SkinPreviewUI' @('Start', 'Update', 'OnGUI')
    Assert-Methods $skinModule 'AvatarColorCtrlSetColorPatch' @('Postfix')
    Assert-Methods $skinModule 'SpawnerTimeToDiePatch' @('Prefix')
}
finally {
    $botModule.Dispose()
    $skinModule.Dispose()
}
