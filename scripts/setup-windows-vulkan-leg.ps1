param([Parameter(Mandatory)][string]$Destination, [switch]$Evidence, [switch]$Validation, [switch]$SkipTestHostStage)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/../native/probes/window-system/windows-loader-witness.ps1"
. "$PSScriptRoot/windows-vulkan-drivers.ps1"
$pin = Get-Content -LiteralPath "$PSScriptRoot/windows-vulkan-leg-driver.json" -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force $Destination, TestResults | Out-Null

function Receive-VerifiedArchive {
    param([string]$Uri, [string]$Name, [string]$Sha256)
    $path = Join-Path $Destination $Name
    Invoke-WebRequest -Uri $Uri -OutFile $path -MaximumRetryCount 3 -RetryIntervalSec 10
    if ((Get-FileHash -Algorithm SHA256 $path).Hash -ne $Sha256) { throw "SHA-256 mismatch for $Name" }
    $path
}

$runtime = Receive-VerifiedArchive `
    'https://sdk.lunarg.com/sdk/download/1.4.363.0/windows/VulkanRT-X64-1.4.363.0-Installer.exe' `
    'vulkan-runtime.exe' '3f03bda2522d1d10d05461ce8a47364f9af6f5dc8642b7c45e43943dba164303'
# native/probes/window-system has a newer lavapipe with LLVM 22. On Mesa 26.2.4 with that LLVM 58 temporal and
# precision tests fail with both providers. https://github.com/APKiwiOrg/KhaozEngine/issues/2268
$mesa = Receive-VerifiedArchive $pin.archive 'lavapipe.zip' $pin.sha256

if ($Validation) {
    # The layer is the one the window-system probe pins.
    $pinned = Get-PinnedDownload "$PSScriptRoot/../native/probes/window-system/setup-windows.ps1" 'vulkan-sdk.exe'
    $sdk = Receive-VerifiedArchive $pinned.Uri 'vulkan-sdk.exe' $pinned.Sha256
    $sdkRoot = Join-Path $Destination 'sdk'
    $installer = Start-Process -FilePath $sdk -ArgumentList @('--root', "`"$sdkRoot`"", '--accept-licenses',
        '--default-answer', '--confirm-command', 'install', 'copy_only=1') -Wait -PassThru
    if ($installer.ExitCode -ne 0) { throw "Vulkan SDK installer exited $($installer.ExitCode)" }
    $layer = (Resolve-Path -LiteralPath "$sdkRoot/Bin/VkLayer_khronos_validation.json").ProviderPath
    $layerLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $layer 'layer')).ProviderPath
}

$installer = Start-Process -FilePath $runtime -ArgumentList '/S' -Wait -PassThru
if ($installer.ExitCode -ne 0) { throw "Vulkan runtime installer exited $($installer.ExitCode)" }
$loader = (Resolve-Path -LiteralPath "$env:SystemRoot/System32/vulkan-1.dll").ProviderPath

$mesaRoot = Join-Path $Destination 'mesa'
Expand-Archive $mesa $mesaRoot
$manifest = (Resolve-Path -LiteralPath "$mesaRoot/share/vulkan/icd.d/lvp_icd.x86_64.json").ProviderPath
$driver = (Resolve-Path -LiteralPath (Get-ManifestLibrary $manifest 'ICD')).ProviderPath
Assert-NoVulkanDriver ([Microsoft.Win32.Registry]::LocalMachine) ([Microsoft.Win32.Registry]::CurrentUser)
# An elevated Vulkan loader ignores VK_DRIVER_FILES, so the registry selects the driver.
$drivers = New-Item -Force 'HKLM:\SOFTWARE\Khronos\Vulkan\Drivers'
New-ItemProperty -LiteralPath $drivers.PSPath -Name $manifest -Value 0 -PropertyType DWord | Out-Null
"Vulkan processor $((Get-CimInstance Win32_Processor)[0].Name)"
Disable-DriverAvx512
if ($Validation) {
    # An elevated loader ignores VK_LAYER_PATH too.
    $layers = New-Item -Force 'HKLM:\SOFTWARE\Khronos\Vulkan\ExplicitLayers'
    New-ItemProperty -LiteralPath $layers.PSPath -Name $layer -Value 0 -PropertyType DWord | Out-Null
    Get-FileHash $layer, $layerLibrary | Format-List
}

$library = (Resolve-Path -LiteralPath "$env:KhaozNativeLibPath/khaoz_native.dll").ProviderPath
if (-not $SkipTestHostStage) {
    python -B scripts/vulkan-suite-evidence.py stage $library --rid win-x64
}
if ($env:GITHUB_ENV) {
    # Mesa has no shader cache on Windows, so each test compiles its shaders again, and optimising them costs more than it saves.
    # https://gitlab.freedesktop.org/mesa/mesa/-/blob/mesa-25.2.5/meson.build#L969
    'KE_WINDOWS_VULKAN_TESTS=1', 'GALLIVM_PERF=nopt' | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
}
Get-Content $manifest
$driverDigest = (Get-FileHash $driver).Hash.ToLowerInvariant()
@{ library = (Get-FileHash $library).Hash.ToLowerInvariant(); driver = $driverDigest
    driver_version = $pin.driver_version; compiler = $pin.compiler } |
    ConvertTo-Json | Out-File -FilePath TestResults/windows-vulkan-provider.json -Encoding utf8NoBOM
if (-not $Evidence) { return }

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * `
    -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'No Visual Studio x64 toolchain was found' }
& "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$audit = Join-Path $Destination 'vulkan-suite-loader.dll'
cl.exe /nologo /std:c++20 /EHsc /W4 /WX /LD /I native/third_party/vulkan-headers/include `
    "/Fo$Destination/vulkan-suite-loader.obj" scripts/vulkan-suite-loader.cpp /link "/OUT:$audit"

$receipt = 'TestResults/profile.json'
@{ driver = $driverDigest; loader = (Get-FileHash $loader).Hash.ToLowerInvariant()
    driver_version = $pin.driver_version; compiler = $pin.compiler } |
    ConvertTo-Json | Out-File -FilePath $receipt -Encoding utf8NoBOM
"VULKAN_SUITE_NATIVE=$library", "VULKAN_SUITE_PROFILE=$receipt", 'VULKAN_SUITE_PYTHON=python',
    "KE_VULKAN_SUITE_SYSTEM_LOADER=$loader", "KE_VULKAN_SUITE_LOADER=$audit", "KHAOZ_NATIVE_VULKAN_LOADER=$audit" |
    Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
Get-Content $receipt
