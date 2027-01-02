$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($IsWindows) { throw 'This test replaces the developer shell and the builder, so it runs on Linux and macOS' }

$work = Join-Path ([IO.Path]::GetTempPath()) "windows-ci-$PID"
$ci = Join-Path $PSScriptRoot '../native-windows-ci.ps1'
$tools = New-Item -ItemType Directory "$work/Microsoft Visual Studio/Installer", "$work/vs/Common7/Tools", "$work/bin", "$work/temp"
$environment = [ordered]@{
    'ProgramFiles(x86)' = $work; RUNNER_TEMP = "$work/temp"; GITHUB_WORKSPACE = $work; PRESET = 'windows-x64'; DOMAINS = 'worlddata'
    PATH = "$work/bin$([IO.Path]::PathSeparator)$env:PATH"; KE_LOG = "$work/log"
    GITHUB_STEP_SUMMARY = "$work/summary"; GITHUB_OUTPUT = "$work/output"
    CMAKE_EXE = 'cmake'; NINJA_EXE = 'ninja'; CTEST_EXE = "$work/bin/ctest"; CCACHE_EXE = "$work/tool box/ccache.exe"
}
foreach ($name in $environment.Keys) { [Environment]::SetEnvironmentVariable($name, $environment[$name]) }
"#!/bin/sh`necho '$work/vs'" | Set-Content "$($tools[0])/vswhere.exe"
@'
function Enter-VsDevShell { param($VsInstallPath, [switch]$SkipAutomaticLocation, $DevCmdArguments) $env:KE_SHELL = 'entered' }
Export-ModuleMember -Function *
'@ | Set-Content "$($tools[1])/Microsoft.VisualStudio.DevShell.dll.psm1"
$digest = 'd1' * 32
@'
#!/bin/sh
case "$*" in
*msvc-tools-digest.py*)
    printf 'digest %s %s\n' "$KE_SHELL" "$4" >> "$KE_LOG"
    [ -z "$KE_DOUBT" ] || { echo "ValueError: $KE_DOUBT" >&2; exit "${KE_DOUBT_EXIT:-1}"; }
    echo "$KE_DIGEST"; exit "${KE_DIGEST_EXIT:-0}" ;;
*check-msvc-object-cache.py*)
    printf 'planted %s %s\n' "$KE_SHELL" "$4" >> "$KE_LOG"
    [ -n "$KE_NO_RECORD" ] || echo "record ${KE_PLANTED:-0}" > "$6"
    exit "${KE_PLANTED:-0}" ;;
*build-qualified.py*)
    printf '%s\n' "$@" '' >> "$KE_LOG"
    [ -z "$KE_BROKEN" ] || { echo 'unit.cpp(3): error C2065: fixture'; exit 7; }
    mkdir -p "$6/source/native" ;;
*) printf 'test %s\n' "$3" >> "$KE_LOG" ;;
esac
'@ | Set-Content "$work/bin/python"
"#!/bin/sh`necho ctest >> `"`$KE_LOG`"" | Set-Content "$work/bin/ctest"
New-Item -ItemType Directory "$work/scripts" | Out-Null
'param($Image, $Heap, $Check, $Symbols, $Dumps)' | Set-Content "$work/scripts/windows-page-heap.ps1"
chmod +x "$($tools[0])/vswhere.exe" "$work/bin/python" "$work/bin/ctest"
'{"msvc_component":"c","msvc_arch":"amd64","msvc_toolset":"14","cc":"cl","cxx":"cl"}' | Set-Content "$work/temp/native-windows-recipe.json"
# PowerShell on Linux reads no module from a file named .dll.
(Get-Content $ci -Raw).Replace('DevShell.dll''', 'DevShell.dll.psm1''') | Set-Content "$work/start.ps1"

$script:failures = 0
function Assert-Equal($Expected, $Actual, [string]$Name) {
    if ("$Expected" -ceq "$Actual") { return }
    Write-Host "FAIL ${Name}: expected '$Expected', got '$Actual'"
    $script:failures++
}

function Invoke-Ci([string]$Mode, [string]$Objects, [hashtable]$Settings = @{}) {
    Remove-Item "$work/log", "$work/summary", "$work/output", "$work/native", "$work/temp/object-fill.json" -Recurse -ErrorAction Ignore
    $env:KE_DIGEST = $digest
    foreach ($name in $Settings.Keys) { [Environment]::SetEnvironmentVariable($name, $Settings[$name]) }
    Push-Location $work
    # A step of GitHub starts the script like this and ends with the code of the last program.
    $script:output = $null | & pwsh -NoProfile -NonInteractive -Command "`$ErrorActionPreference = 'stop'; `$env:PSModulePath = ''; & '$work/start.ps1' -Mode $Mode -Objects '$Objects'; if (Test-Path variable:\LASTEXITCODE) { exit `$LASTEXITCODE }" 2>&1 | Out-String
    $script:exit = $LASTEXITCODE
    Pop-Location
    foreach ($name in $Settings.Keys) { [Environment]::SetEnvironmentVariable($name, $null) }
    $script:log, $script:summary, $script:answer = foreach ($name in 'log', 'summary', 'output') {
        (Get-Content "$work/$name" -Raw -ErrorAction Ignore) ?? ''
    }
}

$store = "--objects`nnative/out/native-objects`n--ccache`n$work/tool box/ccache.exe`n"
$record = "$work/native/out/build/windows-x64/object-fill.json"
try {
    Invoke-Ci worlddata ''
    Assert-Equal 0 $exit "a build without objects$output"
    Assert-Equal $false ($log -match '--objects|--ccache|--compile-all|planted|digest') 'a build without objects knows no ccache'

    Invoke-Ci tools ''
    Assert-Equal 0 $exit "the digest$output"
    Assert-Equal "digest=$digest`n" $answer 'the step says the digest'
    Assert-Equal '' $summary 'a digest leaves no warning'
    Assert-Equal "digest entered $work/tool box/ccache.exe`n" $log 'the digest is read in the developer shell and nothing is built'

    Invoke-Ci worlddata 'reuse'
    Assert-Equal 0 $exit "a build that reuses$output"
    Assert-Equal $true ($log.Contains($store) -and $log -notmatch '--compile-all|planted') 'a build that reuses plants nothing'

    Invoke-Ci worlddata 'fill'
    Assert-Equal 0 $exit "a fill$output"
    Assert-Equal $true $log.StartsWith("planted entered $work/tool box/ccache.exe`n-u`n") 'a fill plants its changes before the build'
    Assert-Equal $true $log.Contains("$store--compile-all`n") 'a fill compiles everything'
    Assert-Equal "filled=true`n" $answer 'a fill says that it left objects'
    Assert-Equal 'record 0' (Get-Content $record -ErrorAction Ignore) 'the record stays beside the results'

    foreach ($settings in @{ KE_PLANTED = '1' }, @{ KE_PLANTED = '1'; KE_NO_RECORD = '1' }) {
        Invoke-Ci worlddata 'fill' $settings
        Assert-Equal 0 $exit "a library whose planted cases failed is built$output"
        Assert-Equal $true ($log.Contains('build-qualified.py') -and $log -notmatch '--objects|--ccache|--compile-all') 'it is built without ccache'
        Assert-Equal "filled=false`n" $answer 'it left no objects'
        Assert-Equal (!$settings.KE_NO_RECORD) (Test-Path $record) 'its record says why'
    }

    foreach ($doubt in @{ KE_DOUBT = 'another ccache' }, @{ KE_DOUBT = 'no digest'; KE_DOUBT_EXIT = '0' }, @{ KE_DIGEST_EXIT = '3' }) {
        $name = "a doubt ($($doubt.Values -join ', '))"
        Invoke-Ci tools '' $doubt
        Assert-Equal 0 $exit "$name leaves the step green$output"
        Assert-Equal "digest=`n" $answer "$name gives no digest"
        Assert-Equal $false ([string]::IsNullOrWhiteSpace($summary)) "$name is in the summary"
    }
    Invoke-Ci worlddata 'reuse' @{ KE_DOUBT = 'another ccache' }
    Assert-Equal 0 $exit "a build with a doubt still builds$output"
    Assert-Equal $true ($log.Contains('build-qualified.py') -and $log -notmatch '--objects|--ccache|--compile-all|planted') 'a build with a doubt uses no ccache'

    Invoke-Ci worlddata 'reuse' @{ KE_BROKEN = '1' }
    Assert-Equal 7 $exit 'a compile error ends with the code of the builder'
    Assert-Equal $true $summary.Contains('unit.cpp(3): error C2065') 'the summary names the compile error'
} finally {
    Remove-Item $work -Recurse -Force
}
if ($failures) { exit 1 }
Write-Host 'The Windows script fills, reuses and doubts as it should.'
