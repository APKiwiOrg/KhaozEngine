param([switch]$Showcase)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot/../native/probes/window-system/windows-loader-witness.ps1"

$probe = Join-Path $env:RUNNER_TEMP 'wsi/window-system-probe.exe'
if (-not (Test-Path -LiteralPath $probe -PathType Leaf)) { throw 'The Vulkan loader witness is missing' }
$layer = (Resolve-Path -LiteralPath $env:KE_WSI_VALIDATION_MANIFEST).Path
$layerLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $layer 'layer')).Path
$manifests = @{
    'win32-lavapipe' = $env:KE_WSI_LAVAPIPE_ICD
    'win32-swiftshader' = $env:KE_WSI_SWIFTSHADER_ICD
}
$profiles = @($env:KE_PACKED_WINDOW_PROFILES -split ' ' | Where-Object { $_ })
if ($Showcase -and ($profiles.Count -ne 1 -or $profiles[0] -ne 'win32-lavapipe')) {
    throw 'Showcase requires the pinned lavapipe profile'
}
if (-not $profiles.Count) { throw 'No Windows profiles were requested' }
New-Item -ItemType Directory -Force $env:KE_PACKED_WORK | Out-Null
$env:VK_LOADER_DEBUG = 'all'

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
        $driverLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $manifest 'ICD')).Path
        $work = Join-Path $env:KE_PACKED_WORK $profile
        $transcript = Join-Path $env:KE_PACKED_WORK "$profile-loader-witness.log"
        $result = @{ Exit = $null; ManifestObserved = $false }
        Invoke-WithVulkanManifest $drivers $manifest {
            Invoke-WithVulkanManifest $layers $layer {
                & $probe --loader-witness ($profile -replace '^win32-', '') 2>&1 | Tee-Object -FilePath $transcript | Out-Host
                $result.LoaderExit = $LASTEXITCODE
                $result.LoaderObserved = $result.LoaderExit -eq 0 -and
                    (Test-LoaderWitness $transcript $manifest $driverLibrary $layer $layerLibrary)
                if (-not $result.LoaderObserved) { return }
                $cell = @("$PSScriptRoot/run-packed-gpu-cell.py", $env:KE_PACKED_FEED,
                    (Join-Path $env:KE_PACKED_FEED 'manifest.json'), 'win-x64', 'jit', '--work', $work, '--window', $profile)
                $runs = @(@{ Command = $cell; Log = 'window.log' })
                if ($Showcase) {
                    $player = @("$PSScriptRoot/run-packed-gpu-showcase.py", 'hosted', '--work', $work,
                        '--feed', $env:KE_PACKED_FEED, '--manifest-sha256', $env:KE_PACKED_MANIFEST, '--host')
                    $runs = @(@{ Command = $player + 'silk'; Log = 'window.log' }
                              @{ Command = $player + 'sdl'; Log = 'window-sdl.log' })
                }
                $result.Exit = 0
                $result.ManifestObserved = $true
                foreach ($run in $runs) {
                    $command = $run.Command
                    python -B @command
                    if ($LASTEXITCODE -ne 0) { $result.Exit = $LASTEXITCODE }
                    $log = Join-Path $work "evidence/$($run.Log)"
                    if (-not ((Test-Path -LiteralPath $log) -and
                            (Test-DriverManifest (Get-Content -LiteralPath $log -Raw) $manifest))) {
                        $result.ManifestObserved = $false
                    }
                }
            }
        }
        $result.Profile = $profile
        $result.ExpectedManifest = $manifest
        $result | ConvertTo-Json | Tee-Object -FilePath (Join-Path $env:KE_PACKED_WORK "$profile-loader.json")
        if (-not $result.LoaderObserved -or $result.Exit -ne 0 -or -not $result.ManifestObserved) { $failed += $profile }
    }
} finally {
    if ($layers) { $layers.Dispose() }
    if ($drivers) { $drivers.Dispose() }
    $hive.Dispose()
}
if ($failed.Count) { throw "Unqualified packed Windows profiles: $($failed -join ', ')" }
