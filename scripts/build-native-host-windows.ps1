param(
    [string]$Python,
    [string]$Builder,
    [string]$Rid,
    [string]$Preset,
    [string]$Build,
    [string]$Domains,
    [string]$CMake,
    [string]$Ninja,
    [string]$ArchiveCache,
    [string]$MsvcComponent,
    [string]$MsvcArch
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products * -requires $MsvcComponent -property installationPath
if (!$vs) {
    throw "The host native build requires $MsvcComponent."
}
& (Join-Path $vs 'Common7/Tools/Launch-VsDevShell.ps1') -Arch $MsvcArch -HostArch $MsvcArch -SkipAutomaticLocation
$env:CC = 'cl'
$env:CXX = 'cl'
& $Python -B $Builder $Rid $Preset $Build "--domains=$Domains" --cmake $CMake --ninja $Ninja --archive-cache $ArchiveCache
exit $LASTEXITCODE
