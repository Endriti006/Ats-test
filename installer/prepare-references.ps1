$ErrorActionPreference = 'Stop'

$gameDirectory = $env:GAME_DIR
if ([string]::IsNullOrWhiteSpace($gameDirectory)) {
    $gameDirectory = 'C:\Program Files (x86)\Hooligansgame'
}

$referenceDirectory = Join-Path $PSScriptRoot 'work\references'
$managedDirectory = Join-Path $gameDirectory 'hgg_Data\Managed'
$bepInExDirectory = Join-Path $gameDirectory 'BepInEx\core'
$references = @(
    @{ Source = (Join-Path $bepInExDirectory 'BepInEx.dll'); Name = 'BepInEx.dll' },
    @{ Source = (Join-Path $bepInExDirectory '0Harmony.dll'); Name = '0Harmony.dll' },
    @{ Source = (Join-Path $managedDirectory 'Assembly-CSharp.dll'); Name = 'Assembly-CSharp.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.dll'); Name = 'UnityEngine.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.CoreModule.dll'); Name = 'UnityEngine.CoreModule.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.AssetBundleModule.dll'); Name = 'UnityEngine.AssetBundleModule.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.AnimationModule.dll'); Name = 'UnityEngine.AnimationModule.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.PhysicsModule.dll'); Name = 'UnityEngine.PhysicsModule.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.AIModule.dll'); Name = 'UnityEngine.AIModule.dll' },
    @{ Source = (Join-Path $managedDirectory 'UnityEngine.IMGUIModule.dll'); Name = 'UnityEngine.IMGUIModule.dll' }
)

New-Item -ItemType Directory -Path $referenceDirectory -Force | Out-Null
foreach ($reference in $references) {
    if (-not (Test-Path -LiteralPath $reference.Source)) {
        throw "Missing build reference: $($reference.Source)"
    }
    Copy-Item -LiteralPath $reference.Source -Destination (Join-Path $referenceDirectory $reference.Name) -Force
}
