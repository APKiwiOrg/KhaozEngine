param(
    [string]$Image,
    [ValidateSet('full', 'standard')][string]$Heap = 'full',
    [string]$Check,
    [string]$Report,
    [string[]]$Symbols = @(),
    [Parameter(Mandatory)][string[]]$Dumps
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$cdb = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/Debuggers/x64/cdb.exe'
if (-not (Test-Path -LiteralPath $cdb -PathType Leaf)) { throw "The console debugger is missing at $cdb" }

if ($Image) {
    $options = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$Image"
    New-Item -Path $options -Force | Out-Null
    Set-ItemProperty -Path $options -Name GlobalFlag -Type DWord -Value 0x02000000
    # Bit 1 keeps the stack of each call. Windows Server 2025 gives each block its own pages with and without bit 0.
    Set-ItemProperty -Path $options -Name PageHeapFlags -Type DWord -Value ($Heap -eq 'full' ? 0x3 : 0x2)
    $folder = (New-Item -ItemType Directory -Force $Dumps[0]).FullName
    $local = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$Image"
    New-Item -Path $local -Force | Out-Null
    Set-ItemProperty -Path $local -Name DumpFolder -Type ExpandString -Value $folder
    Set-ItemProperty -Path $local -Name DumpType -Type DWord -Value 2
    Set-ItemProperty -Path $local -Name DumpCount -Type DWord -Value 4
    # native/tests/doctest_main.cpp leaves a crash to Windows Error Reporting only when it finds its own name here.
    $env:KHAOZ_TEST_CRASH_DUMPS = $Image
    Get-PSDrive -PSProvider FileSystem | Format-Table Name, Used, Free
    return
}

# Registers, stack words and most parameters hold what the process had in memory, and the job log is public. A section
# of the debugger's output therefore keeps only the lines whose shape is known here.
$number = '[0-9a-f`]+'
$outside = 'outside every library'
$python = (Get-Command python, python3 -ErrorAction SilentlyContinue | Select-Object -First 1).Source

function Read-Dump([IO.FileInfo]$File, [Collections.IDictionary]$Steps) {
    # The check runs in every job, so it does without the network. The names it needs are in the job's own symbols.
    $server = $Check ? @() : @("srv*$env:RUNNER_TEMP\symbols*https://msdl.microsoft.com/download/symbols")
    $search = ($server + $Symbols) -join ';'
    $commands = @('.lines') + @($Steps.Keys | ForEach-Object { ".echo ==$_"; $Steps[$_] }) + '.echo ==closing', 'q'
    $sections = @{ opening = [Collections.Generic.List[string]]::new() }
    $section = 'opening'
    foreach ($line in & $cdb -z $File.FullName -y $search -c ($commands -join '; ') 2>&1 | Out-String -Stream) {
        if ($line -match '^==(\w+)$') {
            $section = $Matches[1]
            $sections[$section] = [Collections.Generic.List[string]]::new()
        } else { $sections[$section].Add($line.TrimEnd()) }
    }
    if (-not $sections.ContainsKey('closing')) { $script:unfinished = "The debugger did not finish (exit $LASTEXITCODE), so this report is incomplete." }
    $sections
}

function Get-Place([string]$Site) { $Site -match '^[^\s!+]+(!|\+0x)' ? $Site : $outside }

function Get-Calls([string[]]$Lines) {
    foreach ($line in $Lines) {
        if ($line -match '^[.# ]*(\d+)\s+Id: ') { "thread $($Matches[1])" }
        elseif ($line -match '^([0-9a-f]{2,}) (?:[0-9a-f`]{17} [0-9a-f`]{17}|\(Inline Function\) \S+)\s+(.+)$') {
            "  $($Matches[1]) $(Get-Place $Matches[2])"
        }
    }
}

function Get-NearestSymbols([string[]]$Addresses, [IO.FileInfo]$File) {
    if (-not $Addresses) { return }
    $steps = [ordered]@{}
    foreach ($index in 0..($Addresses.Count - 1)) { $steps["call$index"] = "ln $($Addresses[$index])" }
    $seen = Read-Dump $File $steps
    foreach ($index in 0..($Addresses.Count - 1)) {
        $site, $line = $null
        switch -Regex ($seen["call$index"]) {
            "^\($number\)\s+([^\s!]+!.+?)\s+\|" { $site = $Matches[1] }
            '^(\S.*)\((\d+)\)(\+0x[0-9a-f]+)?$' { $line = " [$($Matches[1]) @ $($Matches[2])]" }
        }
        '  {0:x2} {1}{2}' -f $index, (($site -or -not $script:unfinished) ? (Get-Place $site) : 'not read'), $line
    }
}

function Get-Parameters([string[]]$Record) {
    $Record | Where-Object { $_ -match '^\s+Parameter\[\d+\]: ([0-9a-f]{16})$' } | ForEach-Object { $Matches[1] }
}

function Find-Block([string]$Address, [IO.FileInfo]$File) {
    $found = & $python -B "$PSScriptRoot/windows_page_heap.py" $File.FullName $Address | Out-String
    if (-not $LASTEXITCODE) { $found | ConvertFrom-Json }
}

# After heap damage a pointer can hold bytes of data. Its value is public only where the process had memory, or near null.
function Get-PublicAddress([string]$Address, [object]$Found) {
    ([Convert]::ToUInt64($Address, 16) -lt 64KB -or $Found.block -or $Found.mapped) ? $Address : $outside
}

function Get-Block([string[]]$Record, [string]$Address, [object]$Found, [IO.FileInfo]$File) {
    if ($Record -match 'ExceptionCode: c0000374') {
        $named = @(switch -Regex ((Read-Dump $File ([ordered]@{ heaps = '!heap -s' })).heaps) {
            '^Error address: ([0-9a-f]+)$' { "Error address: $(Get-PublicAddress $Matches[1] (Find-Block $Matches[1] $File))" }
            '^Error type:\s+HEAP_FAILURE_\w+$' { $_ }
        })
        if ($named) { return @('Windows reports heap damage at this address. Without page heap no block keeps a stack.') + $named }
        return 'No heap block can be named, because the debugger does not say which one Windows found damaged.'
    }
    if (-not $Address) { return 'No heap block can be named, because this exception does not say which one it is about.' }
    if (-not $Found) { return 'No heap block can be named, because the dump could not be read.' }
    if (-not $Found.block) {
        if (-not $Found.known) { return 'No heap block can be named, because the dump has no record of page heap that this report can read.' }
        return "No heap block can be named. The address, $(Get-PublicAddress $Address $Found), is in none of the $($Found.known) blocks that page heap knows."
    }
    $block = $Found.block
    "Block $($block.address), $($block.size) bytes, $($block.released ? 'released' : 'in use')"
    if (-not $block.calls) { return 'Its stack could not be read.' }
    if ($block.released) { 'Released by this stack. Page heap drops the stack of the allocation at that moment.' }
    else { 'Allocated by this stack' }
    Get-NearestSymbols $block.calls $File
}

function Get-Sections([IO.FileInfo]$File) {
    $seen = Read-Dump $File ([ordered]@{ record = '.exr -1'; context = '.ecxr'; stack = 'kn 200'; threads = '~*kn 200'; modules = 'lm' })
    $stopped = $seen.opening -match 'has an exception of interest'
    # A .NET crash dump carries no exception stream, and .NET fails on purpose after a fault, so the stream can be about
    # that. The dispatcher frame of the fault holds its context and, 0x4f0 above it, its record.
    $frame = ($stopped ? $seen.stack : $seen.threads) |
        Where-Object { $_ -match "^[0-9a-f]+ ($number) $number\s+ntdll!KiUserExceptionDispatch" } |
        ForEach-Object { $Matches[1] -replace '`', '' } | Select-Object -First 1
    if ($frame) {
        $found = Read-Dump $File ([ordered]@{ record = ".exr $frame+4f0"; context = ".cxr $frame"; stack = 'kn 200' })
        $seen.record, $seen.stack = $found.record, $found.stack
    } elseif (-not $stopped) { $seen.record = $seen.stack = @() }

    $values = @(Get-Parameters $seen.record)
    $address = switch -Regex ($seen.record) {
        'ExceptionCode: c0000005' { $values[1] }
        # A verifier stop holds its magic number, the stop code, the heap, the block and the size of the block. For a
        # block that is released twice it names the heap's own record of the block.
        'ExceptionCode: c0000421' { $values[3] }
    }
    $found = $address ? (Find-Block $address $File) : $null
    $record = @(switch -Regex ($seen.record) {
        '^ExceptionAddress: [0-9a-f]+(?: \((.+)\))?$' { (Get-Place $Matches[1]) -eq $outside ? "ExceptionAddress: $outside" : $_ }
        '^\s*Exception(Code|Flags): ' { $_ }
        '^(Attempt to [a-z -]+ address )([0-9a-f]+)$' { $Matches[1] + (Get-PublicAddress $Matches[2] $found) }
    })
    if ($record -match 'ExceptionCode: c0000421' -and $values[1]) { $record += "Verifier stop code: $($values[1].TrimStart('0'))" }
    $missing = -not $record -and $script:unfinished
    '== exception'
    $record ? $record : ($missing ? 'Not read.' : 'The dump holds no exception.')
    '== heap block'
    $missing ? 'Not read.' : (Get-Block $seen.record $address $found $File)
    '== stack of the stopped thread'
    Get-Calls $seen.stack
    '== every thread'
    Get-Calls $seen.threads
    '== modules'
    $seen.modules | Where-Object { $_ -match "^($number $number\s+\S+)" } | ForEach-Object { $Matches[1] }
}

function Get-Report([IO.FileInfo]$File) {
    "== $($File.Name), $($File.Length) bytes"
    $script:unfinished = $null
    $lines = [Collections.Generic.List[string]]::new()
    # The text of the error can hold what the debugger printed.
    try { Get-Sections $File | ForEach-Object { $lines.Add($_) } }
    catch { $lines.Add("The report of this dump failed in line $($_.InvocationInfo.ScriptLineNumber) and ends here ($($_.Exception.GetType().Name)).") }
    if ($script:unfinished) { $script:unfinished }
    $lines
}

function Get-DumpFiles {
    # The test platform keeps a second copy of each dump beside its attachments.
    $Dumps | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -Filter '*.dmp' } |
        Group-Object Name, Length | ForEach-Object { $_.Group[0] }
}

if ($Check) {
    # The case damages a block on purpose. A report that does not name this block would say nothing after a real crash either.
    $said = & $Check --no-skip --test-suite=crash-report --test-case=DamagesItsOwnHeap 2>&1 | Out-String
    $block = $said -match 'block=(?:0x)?([0-9A-Fa-f]{16})' ? $Matches[1].ToLowerInvariant() : 'none'
    $files = @(Get-DumpFiles)
    $lines = @($files | ForEach-Object { Get-Report $_ })
    $files | Remove-Item
    $text = $lines -join "`n"
    if ($files.Count -ne 1 -or $text -notmatch "Block $block, .* in use(?s:.*)take_damaged_block(?s:.*)== stack of the stopped(?s:.*)release_damaged_block") {
        $lines
        "The program printed the block '$block' and left $($files.Count) dump(s)."
        throw ('This is a fault of the crash report, not of the product. No native test has run yet. The program damaged a block on purpose, ' +
            'and the report above does not name it. A new Windows image or debugger can cause this, see "crash report" in native/README.md.')
    }
    'The crash report names the block that the check damaged on purpose, with the stacks of its allocation and of the stop'
    return
}

if (-not $Report) { throw 'Pass -Image to arm page heap, -Check to try the report or -Report to read the dumps' }
New-Item -ItemType Directory -Force $Report | Out-Null
$files = @(Get-DumpFiles)
if (-not $files) { 'No process left a dump'; return }
"::notice::$($files.Count) dump(s) of crashed processes stay on this runner, because a dump holds the memory and the environment of its process. The report is in this log and in $(Split-Path -Leaf $Report)."
foreach ($file in $files) { Get-Report $file | Tee-Object -FilePath (Join-Path $Report "$($file.BaseName).txt") }
