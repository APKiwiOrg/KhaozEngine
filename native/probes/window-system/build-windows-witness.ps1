param([Parameter(Mandatory)][string]$Output)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$target = (Get-Content "$PSScriptRoot/../../ci/build-recipe.json" -Raw | ConvertFrom-Json).shipping.'win-x64'
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * `
    -requires $target.msvc_component -property installationPath
if (-not $vs) { throw 'No Visual Studio x64 toolchain was found' }
Import-Module "$vs\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation `
    -DevCmdArguments "-arch=$($target.msvc_arch) -host_arch=$($target.msvc_arch) -vcvars_ver=$($target.msvc_toolset)"
cmake -S "$PSScriptRoot" -B $Output -G Ninja -DCMAKE_BUILD_TYPE=Release "-DSDL3_DIR=$env:SDL3_DIR"
cmake --build $Output --target window-system-probe
