param([Parameter(Mandatory)][string]$Root)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$raw = Join-Path $Root 'wsi/window-system-probe.exe'
$candidate = Join-Path $Root 'wsi-candidate/window-system-candidate.exe'
if (-not (Test-Path $raw) -or -not (Test-Path $candidate)) { throw 'The Vulkan probe binaries are missing' }

$qualified = $false
foreach ($profile in @('lavapipe', 'swiftshader')) {
    $extra = @()
    if ($profile -eq 'swiftshader') {
        $env:VK_DRIVER_FILES = $env:KE_WSI_SWIFTSHADER_ICD
        $extra = @('swiftshader')
    } else {
        $env:VK_DRIVER_FILES = $env:KE_WSI_LAVAPIPE_ICD
    }
    if (-not $env:VK_DRIVER_FILES -or -not (Test-Path $env:VK_DRIVER_FILES)) {
        throw "The $profile ICD manifest is missing"
    }
    $path = Join-Path $Root "profile-win32-$profile.txt"
    "icd-profile=$profile manifest=$env:VK_DRIVER_FILES" | Tee-Object -FilePath $path
    & $raw windows @extra 2>&1 | Tee-Object -FilePath $path -Append
    $rawExit = $LASTEXITCODE
    & $candidate windows @extra 2>&1 | Tee-Object -FilePath $path -Append
    $candidateExit = $LASTEXITCODE
    "raw-exit=$rawExit candidate-exit=$candidateExit" | Tee-Object -FilePath $path -Append
    if ($rawExit -notin @(0, 1) -or $candidateExit -notin @(0, 1)) { throw "A $profile probe failed to run" }
    if ($rawExit -eq 0 -and $candidateExit -eq 0) { $qualified = $true }
}
if (-not $qualified) { exit 1 }
exit 0
