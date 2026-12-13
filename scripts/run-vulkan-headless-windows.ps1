param(
    [Parameter(Mandatory)][string]$Bash,
    [Parameter(Mandatory)][string]$Scope
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. "$PSScriptRoot/../native/probes/window-system/windows-loader-witness.ps1"

$driver = (Resolve-Path -LiteralPath $env:KE_WSI_LAVAPIPE_ICD).Path
$layer = (Resolve-Path -LiteralPath $env:KE_WSI_VALIDATION_MANIFEST).Path
$driverLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $driver 'ICD')).Path
$layerLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $layer 'layer')).Path
$probe = "$env:RUNNER_TEMP/vulkan-loader-witness/window-system-probe.exe"
$log = 'TestResults/loader-witness.log'
$hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
$drivers = $null
$layers = $null
try {
    $drivers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\Drivers')
    $layers = $hive.CreateSubKey('SOFTWARE\Khronos\Vulkan\ExplicitLayers')
    Invoke-WithVulkanManifest $drivers $driver {
        Invoke-WithVulkanManifest $layers $layer {
            $env:VK_LOADER_DEBUG = 'all'
            & $probe --loader-witness lavapipe 2>&1 | Tee-Object -FilePath $log
            if ($LASTEXITCODE -ne 0 -or -not (Test-LoaderWitness $log $driver $driverLibrary $layer $layerLibrary)) {
                throw 'The Vulkan loader did not prove the pinned lavapipe ICD and validation layer'
            }
            Remove-Item Env:VK_LOADER_DEBUG
            if ($Scope -eq 'packed') {
                Remove-Item Env:KHAOZ_NATIVE_VULKAN_LOADER
                $env:KE_PACKED_WINDOWS_PROFILE = (Resolve-Path 'TestResults/profile.json').Path
                & $Bash scripts/run-packed-gpu-pair.sh
            } elseif ($Scope -eq 'packed-goldens') {
                & $Bash scripts/run-packed-gpu-goldens.sh
            } else {
                & $Bash scripts/run-vulkan-headless-qualification.sh $Scope
            }
            if ($LASTEXITCODE -ne 0) { throw "Headless Vulkan qualification exited $LASTEXITCODE" }
        }
    }
} finally {
    if ($layers) { $layers.Dispose() }
    if ($drivers) { $drivers.Dispose() }
    $hive.Dispose()
}
