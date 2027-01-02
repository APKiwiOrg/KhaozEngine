param(
    [Parameter(Mandatory)]
    [ValidateSet('shipping', 'native', 'worlddata', 'library', 'tools')]
    [string]$Mode,
    # fill compiles everything into the object store and reuse builds from it. The mode tools only says the digest of
    # the Visual C++ tools, which is empty when nothing can be reused on this machine.
    [ValidateSet('', 'fill', 'reuse')]
    [string]$Objects = ''
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$recipe = Get-Content (Join-Path $env:RUNNER_TEMP 'native-windows-recipe.json') -Raw | ConvertFrom-Json
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products * -requires $recipe.msvc_component -property installationPath
if (!$vs) {
    throw "The Windows native build requires $($recipe.msvc_component)."
}
Import-Module (Join-Path $vs 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation `
    -DevCmdArguments "-arch=$($recipe.msvc_arch) -host_arch=$($recipe.msvc_arch) -vcvars_ver=$($recipe.msvc_toolset)"
if ($Objects -eq 'reuse' -or $Mode -eq 'tools') {
    $digest = ''
    try {
        $PSNativeCommandUseErrorActionPreference = $false
        $answer = @(& python -B native/scripts/msvc-tools-digest.py --ccache "$env:CCACHE_EXE" 2>&1 | ForEach-Object { "$_" })
        if ($LASTEXITCODE -eq 0 -and $answer -and $answer[-1] -match '^[0-9a-f]{64}$') { $digest = $answer[-1] }
        $reason = $answer -join ' '
    } catch {
        $reason = "$_"
    } finally {
        $PSNativeCommandUseErrorActionPreference = $true
    }
    "digest=$digest" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
    if (!$digest) {
        $Objects = ''
        $message = "Windows compiles everything without ccache. $reason"
        Write-Host "::warning::$message"
        $message | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
    }
    # The shell of the step ends with the code of the last program, and a doubt is no failure.
    if ($Mode -eq 'tools') { exit 0 }
}
$env:CC = $recipe.cc
$env:CXX = $recipe.cxx
$buildDirectory = if ($env:BUILD_DIR) { $env:BUILD_DIR } else { "native/out/build/$env:PRESET" }
$domains = if ($Mode -eq 'worlddata') { 'worlddata' } elseif ($env:DOMAINS) { $env:DOMAINS } else {
    python -B native/scripts/check-native-abi.py --list-domains
}
$testSelection = @()
if ($Mode -in 'shipping', 'native') {
    $testSelection = @('--without-tests', 'worlddata')
}
$buildSelection = @(if ($Mode -eq 'library') { '--library-only' } else { $testSelection })
# The byte check of the run reads this record. Any code but 0 leaves the store empty and the build goes on without ccache.
$fillRecord = if ($Objects -eq 'fill') { Join-Path $env:RUNNER_TEMP 'object-fill.json' }
if ($fillRecord) {
    $PSNativeCommandUseErrorActionPreference = $false
    python -B native/scripts/check-msvc-object-cache.py --ccache "$env:CCACHE_EXE" --record $fillRecord
    if ($LASTEXITCODE -ne 0) { $Objects = '' }
    $PSNativeCommandUseErrorActionPreference = $true
}
if ($Objects) {
    $buildSelection += '--objects', 'native/out/native-objects', '--ccache', $env:CCACHE_EXE
    if ($Objects -eq 'fill') { $buildSelection += '--compile-all' }
}
$archiveCache = Join-Path $env:RUNNER_TEMP 'native-build-tool-archives'

$PSNativeCommandUseErrorActionPreference = $false
$lastLines = [System.Collections.Generic.Queue[string]]::new()
$compileErrors = & python -u -B native/scripts/build-qualified.py win-x64 $env:PRESET $buildDirectory "--domains=$domains" `
    --cmake $env:CMAKE_EXE --ninja $env:NINJA_EXE --archive-cache $archiveCache @buildSelection 2>&1 |
    ForEach-Object {
        $line = "$_"
        Write-Host $line
        $lastLines.Enqueue($line)
        if ($lastLines.Count -gt 30) { [void]$lastLines.Dequeue() }
        if ($line -match '^\s*(?:[A-Za-z]:)?[^\r\n]+?(?:\(\d+(?:,\d+)?\)|:\d+(?::\d+)?)\s*:\s*(?:fatal )?error\b') {
            $line.Trim()
        }
    }
$compileExit = $LASTEXITCODE
$PSNativeCommandUseErrorActionPreference = $true
if ($compileExit -ne 0) {
    $diagnostics = @($compileErrors | Select-Object -Unique)
    $title = 'Windows compile errors'
    if (!$diagnostics) {
        # The linker, CMake and the build check name no source line.
        $diagnostics = @($lastLines)
        $title = 'Windows build failed, the last lines of its output'
    }
    @('', "## $title", '') + @($diagnostics | ForEach-Object { "    $_" }) |
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
    Write-Host "Recorded $($diagnostics.Count) lines in the job summary."
    exit $compileExit
}
if ($fillRecord) {
    Copy-Item -LiteralPath $fillRecord -Destination $buildDirectory -ErrorAction Ignore
    "filled=$(($Objects -eq 'fill').ToString().ToLowerInvariant())" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
}

$build = Join-Path $PWD $buildDirectory
if ($Mode -in 'shipping', 'native' -and ($domains -split ';') -contains 'gpu') {
    $waitFixture = Get-Item -LiteralPath (Join-Path $build 'khaoz_gpu_wait_fixture.dll')
    foreach ($name in 'khaoz_gpu_window_fixture.dll', 'khaoz_native_stale_abi_fixture.dll') {
        $null = Get-Item -LiteralPath (Join-Path $build $name)
    }
    $exports = dumpbin /NOLOGO /EXPORTS $waitFixture.FullName
    $exports | Write-Host
    foreach ($symbol in 'gpu_fixture_control', 'vkGetInstanceProcAddr', 'vkGetDeviceProcAddr') {
        if (-not ($exports -match "\b$symbol(\s|$)")) {
            throw "The Windows Vulkan wait fixture did not export $symbol."
        }
    }
}
if ($Mode -ne 'library') {
    $ctestResults = Join-Path $build 'ctest.xml'
    $compileCommands = Join-Path $build 'compile_commands.json'
    Push-Location (Join-Path $build 'source/native')
    try {
        python -B scripts/check-native-fp-scope.py $compileCommands "--domains=$domains" --tests @testSelection
        python -B scripts/check-native-build-flags.py win-x64 (Join-Path $build 'qualified-compile-commands.json') `
            "--domains=$domains" --test-compile-commands $compileCommands @testSelection
        $heap = Join-Path $env:GITHUB_WORKSPACE 'scripts/windows-page-heap.ps1'
        & $heap -Image khaoz_native_tests.exe -Heap standard -Dumps "$env:RUNNER_TEMP/native-dumps"
        & $heap -Check (Join-Path $build 'khaoz_native_tests.exe') -Symbols $build -Dumps "$env:RUNNER_TEMP/native-dumps"
        & $env:CTEST_EXE -LE gpu-driver -j 4 --preset $env:PRESET --test-dir $build --no-tests=error --output-junit $ctestResults
    } finally {
        Pop-Location
    }
    $required = @(if ($Mode -eq 'worlddata') { '--require-save-kills' } else { $testSelection })
    python -B native/scripts/check-required-tests.py $ctestResults --suite ctest "--domains=$domains" @required
    if ($Mode -eq 'native') {
        python -B native/scripts/check-required-tests.py $ctestResults --suite ctest-gpu-abi
    }
    if (($domains -split ';') -contains 'platform') {
        $env:KE_NATIVE_DESKTOP_TEST_DRIVER = 'windows'
        foreach ($case in 'WindowAbiDesktopDriver', 'WindowAbiWin32IconPair', 'WindowAbiWin32ClipboardContention') {
            & (Join-Path $build 'khaoz_native_tests.exe') --khaoz-expect-cases=1 --test-suite=platform "--test-case=$case"
        }
        dumpbin /NOLOGO /DEPENDENTS (Join-Path $build 'src/platform/tests/khaoz_native_sdl_dependency_probe.exe')
        & $env:NINJA_EXE -C $build -t commands khaoz_native_sdl_dependency_probe | Select-Object -Last 1
    }
}

if ($Mode -in 'shipping', 'library') {
    $env:KhaozNativePython = 'python'
    $stage = ($env:RUNNER_TEMP + '/native-stage').Replace('\', '/')
    & "$env:ProgramFiles\Git\bin\bash.exe" native/scripts/stage-library.sh $buildDirectory win-x64 $stage "${env:ImageOS} ${env:ImageVersion}"
}
