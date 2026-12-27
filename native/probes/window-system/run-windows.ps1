param([Parameter(Mandatory)][string]$Root, [switch]$CompareManaged, [switch]$CompareScene)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot/windows-loader-witness.ps1"

$raw = Join-Path $Root 'wsi/window-system-probe.exe'
$candidate = Join-Path $Root 'wsi-candidate/window-system-candidate.exe'
if (-not (Test-Path $raw) -or -not (Test-Path $candidate)) { throw 'The Vulkan probe binaries are missing' }
$layer = (Resolve-Path -LiteralPath $env:KE_WSI_VALIDATION_MANIFEST).Path
$layerLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $layer 'layer')).Path

$env:VK_LOADER_DEBUG = 'all'
$hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
$drivers = $null
$layers = $null
$failed = @()
try {
    $drivers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\Drivers')
    $layers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\ExplicitLayers')
    foreach ($profile in @('lavapipe', 'swiftshader')) {
        $extra = @()
        # SwiftShader draws the same scene, but needs over two seconds for a frame.
        $drawScene = $CompareScene -and $profile -ne 'swiftshader'
        if ($profile -eq 'swiftshader') {
            $manifest = (Resolve-Path -LiteralPath $env:KE_WSI_SWIFTSHADER_ICD).Path
            $extra = @('swiftshader')
        } else {
            $manifest = (Resolve-Path -LiteralPath $env:KE_WSI_LAVAPIPE_ICD).Path
        }
        $library = (Resolve-Path -LiteralPath (Get-ManifestLibrary $manifest 'ICD')).Path
        $path = Join-Path $Root "profile-win32-$profile.txt"
        "icd-profile=$profile manifest=$manifest library=$library" | Tee-Object -FilePath $path
        $receipt = @{}
        Invoke-WithVulkanManifest $drivers $manifest {
            Invoke-WithVulkanManifest $layers $layer {
                $loaderLog = Join-Path $Root "profile-win32-$profile-loader.txt"
                & $raw --loader-witness $profile 2>&1 | Tee-Object -FilePath $loaderLog
                $receipt.Loader = $LASTEXITCODE -eq 0 -and
                    (Test-LoaderWitness $loaderLog $manifest $library $layer $layerLibrary)

                $rawLog = Join-Path $Root "profile-win32-$profile-raw.txt"
                $candidateLog = Join-Path $Root "profile-win32-$profile-candidate.txt"
                & $raw windows @extra 2>&1 | Tee-Object -FilePath $rawLog
                $receipt.Raw = $LASTEXITCODE
                & $candidate windows @extra 2>&1 | Tee-Object -FilePath $candidateLog
                $receipt.Candidate = $LASTEXITCODE
                $receipt.Loader = $receipt.Loader -and
                    (Test-DriverManifest (Get-Content -LiteralPath $rawLog -Raw) $manifest) -and
                    (Test-DriverManifest (Get-Content -LiteralPath $candidateLog -Raw) $manifest)
                if ($CompareManaged) {
                    python -B "$PSScriptRoot/run-managed.py" Win32 "win32-$profile" $Root |
                        Tee-Object -FilePath (Join-Path $Root "profile-win32-$profile-comparison.txt")
                    $receipt.Comparison = $LASTEXITCODE
                    $appLogs = @(Get-ChildItem -LiteralPath $Root -Filter "profile-win32-$profile-*-app.txt")
                    $observed = @($appLogs | Where-Object {
                        Test-DriverManifest (Get-Content -LiteralPath $_.FullName -Raw) $manifest })
                    $receipt.Loader = $receipt.Loader -and $appLogs.Count -eq 4 -and $observed.Count -eq 4
                }
                if ($drawScene) {
                    python -B "$PSScriptRoot/run-managed.py" Win32 "win32-$profile" $Root --scene |
                        Tee-Object -FilePath (Join-Path $Root "profile-scene-win32-$profile-comparison.txt")
                    $receipt.Scene = $LASTEXITCODE
                    $sceneLogs = @(Get-ChildItem -LiteralPath $Root -Filter "profile-scene-win32-$profile-*-app.txt")
                    $observed = @($sceneLogs | Where-Object {
                        Test-DriverManifest (Get-Content -LiteralPath $_.FullName -Raw) $manifest })
                    $receipt.Loader = $receipt.Loader -and $sceneLogs.Count -eq 4 -and $observed.Count -eq 4
                }
            }
        }
        "loader-proven=$($receipt.Loader) raw-exit=$($receipt.Raw) candidate-exit=$($receipt.Candidate) comparison-exit=$($receipt.Comparison) scene-exit=$($receipt.Scene)" |
            Tee-Object -FilePath $path -Append
        if ($receipt.Candidate -eq 3) {
            'profile=candidate-frame-failed' | Tee-Object -FilePath $path -Append
        } elseif (-not $receipt.Loader) {
            'profile=unproven-loader' | Tee-Object -FilePath $path -Append
        } elseif ($receipt.Raw -eq 0 -and $receipt.Candidate -eq 0) {
            $qualification = if ($CompareManaged -and $receipt.Comparison -ne 0) {
                'profile=appwindow-comparison-failed'
            } elseif ($drawScene -and $receipt.Scene -ne 0) {
                'profile=scene-comparison-failed'
            } else {
                'profile=qualified'
            }
            $qualification | Tee-Object -FilePath $path -Append
        } elseif ($receipt.Raw -in @(0, 1) -and $receipt.Candidate -in @(0, 1)) {
            'profile=unqualified' | Tee-Object -FilePath $path -Append
        }
        if ($receipt.Raw -notin @(0, 1) -or $receipt.Candidate -notin @(0, 1, 3)) {
            throw "A $profile window probe failed to run"
        }
        if (-not ($receipt.Loader -and $receipt.Raw -eq 0 -and $receipt.Candidate -eq 0) -or
            ($CompareManaged -and $receipt.Comparison -ne 0) -or
            ($drawScene -and $receipt.Scene -ne 0)) { $failed += $profile }
    }
} finally {
    if ($layers) { $layers.Dispose() }
    if ($drivers) { $drivers.Dispose() }
    $hive.Dispose()
}
if ($failed.Count -ne 0) {
    "unqualified-profiles=$($failed -join ',')"
    exit 1
}
exit 0
