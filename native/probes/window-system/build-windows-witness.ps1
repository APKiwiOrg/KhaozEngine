param([Parameter(Mandatory)][string]$Output)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * `
    -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'No Visual Studio x64 toolchain was found' }
& "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
cmake -S "$PSScriptRoot" -B $Output -G Ninja -DCMAKE_BUILD_TYPE=Release "-DSDL3_DIR=$env:SDL3_DIR"
cmake --build $Output --target window-system-probe
