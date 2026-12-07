param([Parameter(Mandatory)][string]$Root, [switch]$CompareManaged)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot/windows-loader-witness.ps1"

function Invoke-WithVulkanManifest {
    param([Microsoft.Win32.RegistryKey]$Key, [string]$RegistryManifest, [scriptblock]$Action)
    $previous = @{}
    try {
        foreach ($name in $Key.GetValueNames()) {
            $previous[$name] = @{
                Value = $Key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                Kind = $Key.GetValueKind($name)
            }
            $Key.SetValue($name, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        $Key.SetValue($RegistryManifest, 0, [Microsoft.Win32.RegistryValueKind]::DWord)
        & $Action
    } finally {
        if (-not $previous.ContainsKey($RegistryManifest)) { $Key.DeleteValue($RegistryManifest, $false) }
        foreach ($name in $previous.Keys) {
            $Key.SetValue($name, $previous[$name].Value, $previous[$name].Kind)
        }
    }
}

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
                    foreach ($provider in @('managed', 'cpp')) {
                        $appLog = Join-Path $Root "profile-win32-$profile-$provider-app.txt"
                        $receipt.Loader = $receipt.Loader -and
                            (Test-DriverManifest (Get-Content -LiteralPath $appLog -Raw) $manifest)
                    }
                }
            }
        }
        "loader-proven=$($receipt.Loader) raw-exit=$($receipt.Raw) candidate-exit=$($receipt.Candidate) comparison-exit=$($receipt.Comparison)" |
            Tee-Object -FilePath $path -Append
        if ($receipt.Candidate -eq 3) {
            'profile=candidate-frame-failed' | Tee-Object -FilePath $path -Append
        } elseif (-not $receipt.Loader) {
            'profile=unproven-loader' | Tee-Object -FilePath $path -Append
        } elseif ($receipt.Raw -eq 0 -and $receipt.Candidate -eq 0) {
            $qualification = if ($CompareManaged -and $receipt.Comparison -ne 0) {
                'profile=appwindow-comparison-failed'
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
            ($CompareManaged -and $receipt.Comparison -ne 0)) { $failed += $profile }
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
