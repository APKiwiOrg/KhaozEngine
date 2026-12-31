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
    [string]$MsvcArch,
    [string]$MsvcToolset,
    [string]$Scope
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products * -requires $MsvcComponent -property installationPath
if (!$vs) {
    throw "The host native build requires $MsvcComponent."
}
Import-Module (Join-Path $vs 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation `
    -DevCmdArguments "-arch=$MsvcArch -host_arch=$MsvcArch -vcvars_ver=$MsvcToolset"
$env:CC = 'cl'
$env:CXX = 'cl'
$libraryOnly = @(if ($Scope -eq 'library') { '--library-only' })
$withoutWorldData = @(if ($Scope -eq 'without-worlddata') { '--without-tests'; 'worlddata' })
& $Python -B $Builder $Rid $Preset $Build "--domains=$Domains" --cmake $CMake --ninja $Ninja --archive-cache $ArchiveCache @libraryOnly @withoutWorldData
exit $LASTEXITCODE
