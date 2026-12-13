$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot/../native/probes/window-system/windows-loader-witness.ps1"

$layer = (Resolve-Path -LiteralPath $env:KE_WSI_VALIDATION_MANIFEST).Path
$manifests = @{
    'win32-lavapipe' = $env:KE_WSI_LAVAPIPE_ICD
    'win32-swiftshader' = $env:KE_WSI_SWIFTSHADER_ICD
}
$profiles = @($env:KE_PACKED_WINDOW_PROFILES -split ' ' | Where-Object { $_ })
if (-not $profiles.Count) { throw 'No Windows profiles were requested' }

$hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
$drivers = $null
$layers = $null
$failed = @()
try {
    $drivers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\Drivers')
    $layers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\ExplicitLayers')
    foreach ($profile in $profiles) {
        $manifest = (Resolve-Path -LiteralPath $manifests[$profile]).Path
        $work = Join-Path $env:KE_PACKED_WORK $profile
        $result = @{}
        Invoke-WithVulkanManifest $drivers $manifest {
            Invoke-WithVulkanManifest $layers $layer {
                $cell = @("$PSScriptRoot/run-packed-gpu-cell.py", $env:KE_PACKED_FEED,
                    (Join-Path $env:KE_PACKED_FEED 'manifest.json'), 'win-x64', 'jit', '--work', $work, '--window', $profile)
                python -B @cell
                $result.Exit = $LASTEXITCODE
                $log = Join-Path $work 'evidence/window.log'
                $result.ManifestObserved = (Test-Path -LiteralPath $log) -and
                    (Test-DriverManifest (Get-Content -LiteralPath $log -Raw) $manifest)
            }
        }
        $result.Profile = $profile
        $result.ExpectedManifest = $manifest
        $result | ConvertTo-Json | Tee-Object -FilePath (Join-Path $env:KE_PACKED_WORK "$profile-loader.json")
        if ($result.Exit -ne 0 -or -not $result.ManifestObserved) { $failed += $profile }
    }
} finally {
    if ($layers) { $layers.Dispose() }
    if ($drivers) { $drivers.Dispose() }
    $hive.Dispose()
}
if ($failed.Count) { throw "Unqualified packed Windows profiles: $($failed -join ', ')" }
