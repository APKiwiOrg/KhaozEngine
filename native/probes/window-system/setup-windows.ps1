param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/windows-loader-witness.ps1"
New-Item -ItemType Directory -Force $Destination | Out-Null

function Receive-VerifiedArchive {
    param([string]$Uri, [string]$Name, [string]$Sha256)
    $path = Join-Path $Destination $Name
    Invoke-WebRequest -Uri $Uri -OutFile $path
    if ((Get-FileHash -Algorithm SHA256 $path).Hash -ne $Sha256) {
        throw "SHA-256 mismatch for $Name"
    }
    $path
}

$sdk = Receive-VerifiedArchive `
    'https://sdk.lunarg.com/sdk/download/1.4.363.1/windows/vulkansdk-windows-X64-1.4.363.1.exe' `
    'vulkan-sdk.exe' 'c02932bd9a968b22d404536108adaacac908c081cd6b0113f5bfefc523dd0a6a'
$runtime = Receive-VerifiedArchive `
    'https://sdk.lunarg.com/sdk/download/1.4.363.0/windows/VulkanRT-X64-1.4.363.0-Installer.exe' `
    'vulkan-runtime.exe' '3f03bda2522d1d10d05461ce8a47364f9af6f5dc8642b7c45e43943dba164303'
# Mesa 26.2.4 to 26.2.6 report a cut pipeline cache header, so no Vulkan device saves its cache there.
# https://gitlab.freedesktop.org/mesa/mesa/-/commit/2e1898729c9cb2c614e2027f61c2fc4702d200a6
$mesa = Receive-VerifiedArchive `
    'https://github.com/jakoch/rasterizers/releases/download/20260730/lavapipe-x64-26.1.5.zip' `
    'lavapipe.zip' '89a6af938bc6aa60989d468d1a7d5e05f443661ad210fb2e3b2f710834a87cdc'
$swiftshader = Receive-VerifiedArchive `
    'https://github.com/jakoch/rasterizers/releases/download/20261005/swiftshader-win64-5.0.0.1.zip' `
    'swiftshader.zip' '657dd4f5ec5f4f05a10bcb7d6227b74a7cfdf1859b4ab3452f3c1764aee24c34'
$sdl = Receive-VerifiedArchive `
    'https://github.com/libsdl-org/SDL/releases/download/release-3.4.22/SDL3-devel-3.4.22-VC.zip' `
    'sdl.zip' '8e2abf2c6a0d91593b1cc9af6da5368f916da7fc8defae1bb1921247ba30954b'

$sdkRoot = Join-Path $Destination 'sdk'
$installer = Start-Process -FilePath $sdk -ArgumentList @('--root', "`"$sdkRoot`"", '--accept-licenses',
    '--default-answer', '--confirm-command', 'install', 'copy_only=1') -Wait -PassThru
if ($installer.ExitCode -ne 0) { throw "Vulkan SDK installer exited $($installer.ExitCode)" }
$installer = Start-Process -FilePath $runtime -ArgumentList '/S' -Wait -PassThru
if ($installer.ExitCode -ne 0) { throw "Vulkan runtime installer exited $($installer.ExitCode)" }

$mesaRoot = Join-Path $Destination 'mesa'
Expand-Archive $mesa $mesaRoot
Expand-Archive $sdl (Join-Path $Destination 'sdl')
$driver = Join-Path $mesaRoot 'bin/vulkan_lvp.dll'
if (-not (Test-Path -LiteralPath $driver -PathType Leaf)) { throw 'The lavapipe ICD binary is missing' }
$driver = (Resolve-Path -LiteralPath $driver).ProviderPath
$icd = Join-Path $mesaRoot 'lavapipe.json'
@{
    file_format_version = '1.0.0'
    ICD = @{ library_path = $driver; api_version = '1.3.0' }
} | ConvertTo-Json -Depth 2 | Out-File -FilePath $icd -Encoding utf8NoBOM
$swiftRoot = Join-Path $Destination 'swiftshader'
Expand-Archive $swiftshader $swiftRoot
$swiftDriver = Join-Path $swiftRoot 'vk_swiftshader.dll'
$swiftIcd = Join-Path $swiftRoot 'vk_swiftshader_icd.json'
if (-not (Test-Path $swiftDriver) -or -not (Test-Path $swiftIcd)) {
    throw 'The pinned SwiftShader ICD binary or manifest is missing'
}
$sdlConfig = @(Get-ChildItem -Path (Join-Path $Destination 'sdl') -Recurse -Filter 'SDL3Config.cmake')
if ($sdlConfig.Count -ne 1) { throw "Expected one SDL3 CMake package, found $($sdlConfig.Count)" }

$bin = Join-Path $sdkRoot 'Bin'
$layer = Join-Path $bin 'VkLayer_khronos_validation.json'
if (-not (Test-Path $layer)) { throw 'The Vulkan validation layer manifest is missing' }
$layerLibrary = (Resolve-Path -LiteralPath (Get-ManifestLibrary $layer 'layer')).Path
$loader = Join-Path $env:SystemRoot 'System32/vulkan-1.dll'
if (-not (Test-Path $loader)) { throw 'The Vulkan loader is missing' }
"VULKAN_SDK=$sdkRoot", "KE_WSI_VALIDATION_MANIFEST=$layer", "KHAOZ_NATIVE_VULKAN_LOADER=$loader",
    "KE_WSI_LAVAPIPE_ICD=$icd", "KE_WSI_SWIFTSHADER_ICD=$swiftIcd", "SDL3_DIR=$($sdlConfig[0].DirectoryName)" |
    Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
$bin | Out-File -FilePath $env:GITHUB_PATH -Encoding utf8 -Append
Get-FileHash $sdk, $runtime, $mesa, $swiftshader, $sdl, $layer, $layerLibrary, $loader, $driver, $icd, $swiftDriver, $swiftIcd |
    Format-List
Get-Content $icd, $swiftIcd
