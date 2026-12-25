$ErrorActionPreference = 'Stop'
if ($IsWindows) { throw 'This test replaces the debugger with a shell script, so it runs on Linux and macOS' }

$work = Join-Path ([IO.Path]::GetTempPath()) "page-heap-$PID"
$kits = New-Item -ItemType Directory "$work/Windows Kits/10/Debuggers/x64"
# It prints the recorded answer to each command, leaves a list of the commands and can fail at one of them.
@'
#!/bin/sh
cat "$KE_ANSWERS/opening"
printf '%s\n' "$6" | sed 's/; /\n/g' | while IFS= read -r command; do
    [ "$command" != "$KE_FAILS_AT" ] || exit 3
    case "$command" in
        '.echo '*) printf '%s\n' "${command#.echo }" ;;
        .lines|q) ;;
        *) printf '%s\n' "$command" >> "$KE_ANSWERS/asked"; cat "$KE_ANSWERS/$command" ;;
    esac
done
'@ | Set-Content "$kits/cdb.exe"
# The program of the check: it says which block it damaged, and Windows leaves a dump of it.
@'
#!/bin/sh
echo "block=$KE_DAMAGED"
[ -z "$KE_LEAVES" ] || cp "$KE_LEAVES" "$KE_ANSWERS/dumps/check.exe.9.dmp"
exit 1
'@ | Set-Content "$work/check.exe"
chmod +x "$kits/cdb.exe" "$work/check.exe"
[Environment]::SetEnvironmentVariable('ProgramFiles(x86)', $work)
$env:RUNNER_TEMP = $work
$python = (Get-Command python3, python -ErrorAction SilentlyContinue | Select-Object -First 1).Source
& $python -B "$PSScriptRoot/page_heap_sample.py" "$work/sample"

$secret = '6574616c'
$withException = "Loading Dump File`nThis dump file has an exception of interest stored in it.`nENVMARK=$secret"
$registers = "rax=0000025d875cbfb4 rbx=$secret`ntests!memcpy+0x11c:`n00007ff7``b8396edc 8908 mov dword ptr [rax],ecx ds:0000025d``875cbfb4=$secret"
$threads = @"

#  0  Id: 23e8.390 Suspend: 0 Teb: 0000008d``76300000 Unfrozen "$secret"
 # Child-SP          RetAddr               Call Site
00 0000008d``764fe000 00007fff``dfb5f2dc     ntdll!NtWaitForMultipleObjects+0x14
01 0000008d``764fe100 00000000``$secret     ntdll!KiUserExceptionDispatch+0x2e
02 0000008d``764fe200 00000000``00000000     0x$secret
"@
$modules = "start             end                 module name`n00007ff7``b8260000 00007ff7``b8406000   tests   C (private pdb symbols)  D:\$secret\tests.pdb"

function Get-Stack([string[]]$Sites) {
    " # Child-SP          RetAddr               Call Site"
    foreach ($index in 0..($Sites.Count - 1)) { "{0:x2} 0000008d``764ff4a8 00000000``$secret     {1}" -f $index, $Sites[$index] }
}

function Get-Record([string]$Code, [string[]]$Values, [string]$More = '', [string]$At = '00007ff7b8396edc (tests!memcpy+0x000000000000011c)') {
    "ExceptionAddress: $At"
    "   ExceptionCode: $Code"
    '  ExceptionFlags: 00000000'
    "NumberParameters: $($Values.Count)"
    if ($Values) { foreach ($index in 0..($Values.Count - 1)) { "   Parameter[$index]: $($Values[$index])" } }
    $More
}

function Get-Nearest([string]$Site) { "*** WARNING: Unable to verify checksum`nD:\tests.cpp(24)+0x12`n(00007ff7``b8261d30)   $Site   |  (00007ff7``b8261d60)   tests!$secret" }

$lateWrite = '0000000000000001', '0000025d875cbfb4'
$pastEnd = '0000000032725641', '000000000000000f', '000001c4292b1000', '000001c4299dbfb0', '0000000000000048', "00000000$secret"
$stop = Get-Stack 'verifier!VerifierStopMessage+0x2f2', 'tests!release_damaged_block+0x13'
$wild = "0000${secret}6b65"
$released = 'Block 0000025d875cbfb0, 72 bytes, released', 'Released by this stack', '  00 verifier!Free+0xa3', '  01 tests!release_first+0x13'
$incomplete = 'The debugger did not finish (exit 3), so this report is incomplete.'
$untrue = 'The dump holds no exception', 'does not say which one'
$cases = [ordered]@{
    'a write into a released block' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' $lateWrite 'Attempt to write to address 0000025d875cbfb4'
            'kn 200' = Get-Stack 'tests!memcpy+0x11c [memcpy.asm @ 220]', 'tests!write_late+0x27 [tests.cpp @ 23]'
        }
        Shown = $released + 'ExceptionCode: c0000005', 'Attempt to write to address 0000025d875cbfb4', '  01 tests!write_late+0x27 [tests.cpp @ 23]'
    }
    'a block that was damaged past its end' = @{
        Answers = @{ '.exr -1' = Get-Record 'c0000421 (Verifier stop)' $pastEnd; 'kn 200' = $stop }
        Shown = 'ExceptionCode: c0000421', 'Verifier stop code: f', 'Block 000001c4299dbfb0, 72 bytes, in use', 'Allocated by this stack',
            '  00 verifier!Allocate+0x36e', '  01 tests!take_damaged_block+0x13 [D:\tests.cpp @ 24]', '  01 tests!release_damaged_block+0x13'
    }
    'a block that is released twice' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000421 (Verifier stop)' '0000000032725641', '0000000000000007', '000001c4292b1000', '000001c4292b20d0', '0000000000000048', '0000000000000000'
            'kn 200' = $stop
        }
        Shown = $released + 'Verifier stop code: 7', '  01 tests!release_damaged_block+0x13'
    }
    'heap damage that Windows found without page heap' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000374' '00007fffdfcea0e0'
            'kn 200' = Get-Stack 'ntdll!RtlReportFatalFailure+0x9', 'tests!release_block+0x13'
            '!heap -s' = "Details:`nHeap address:  0000022a6cfc0000`nError address: 000001c4292b1100`nError type:    HEAP_FAILURE_BLOCK_NOT_BUSY`n$secret"
        }
        Shown = 'ExceptionCode: c0000374', 'Error address: 000001c4292b1100', 'HEAP_FAILURE_BLOCK_NOT_BUSY', '  01 tests!release_block+0x13'
    }
    'a wild pointer that Windows refused to release' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000374' '00007fffdfcea0e0'
            'kn 200' = Get-Stack 'ntdll!RtlReportFatalFailure+0x9'
            '!heap -s' = "Error address: $wild`nError type:    HEAP_FAILURE_INVALID_ARGUMENT"
        }
        Shown = 'Error address: outside every library', 'HEAP_FAILURE_INVALID_ARGUMENT'
    }
    'a write through a wild pointer' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' '0000000000000001', $wild "Attempt to write to address $wild"
            'kn 200' = Get-Stack 'tests!write_late+0x27'
        }
        Shown = 'ExceptionAddress: 00007ff7b8396edc (tests!memcpy', 'Attempt to write to address outside every library',
            'No heap block can be named. The address, outside every library, is in none of the 2 blocks'
    }
    'a call through a wild pointer' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' '0000000000000008', $wild "Attempt to execute non-executable address $wild" $wild
            'kn 200' = Get-Stack "0x00006574``616c6b65", 'tests!call_it+0x12'
        }
        Shown = 'ExceptionAddress: outside every library', 'Attempt to execute non-executable address outside every library',
            '  00 outside every library', '  01 tests!call_it+0x12'
    }
    'an access to memory that is no block' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' '0000000000000001', '000001c4292b1100' 'Attempt to write to address 000001c4292b1100'
            'kn 200' = Get-Stack 'tests!write_late+0x27'
        }
        Shown = 'Attempt to write to address 000001c4292b1100', 'The address, 000001c4292b1100, is in none of the 2 blocks'
    }
    'a verifier stop without its parameters' = @{
        Answers = @{ '.exr -1' = Get-Record 'c0000421 (Verifier stop)' @(); 'kn 200' = $stop }
        Shown = 'ExceptionCode: c0000421', 'No heap block can be named, because this exception', '  01 tests!release_damaged_block+0x13'
    }
    'an access violation outside the heap' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' '0000000000000000', '0000000000000010' 'Attempt to read from address 0000000000000010'
            'kn 200' = Get-Stack 'tests!read_nothing+0x12', "0x00000000``$secret"
        }
        Shown = 'No heap block can be named. The address, 0000000000000010, is in none of the 2 blocks', '  00 tests!read_nothing+0x12', '  01 outside every library'
    }
    'a dump that holds no memory' = @{
        Dump = "$PSScriptRoot/page_heap_sample.py"
        Answers = @{ '.exr -1' = Get-Record 'c0000005 (Access violation)' $lateWrite; 'kn 200' = Get-Stack 'tests!write_late+0x27' }
        Shown = 'No heap block can be named, because the dump could not be read', '  00 tests!write_late+0x27'
    }
    'an exception that is about no address' = @{
        Answers = @{ '.exr -1' = Get-Record 'c0000409 (Security check failure or stack buffer overrun)' '0000000000000007'; 'kn 200' = Get-Stack 'tests!abort+0x4e' }
        Shown = 'No heap block can be named, because this exception', '  00 tests!abort+0x4e'
    }
    'a fault after which .NET ended the process on purpose' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' '0000000000000008'
            'kn 200' = Get-Stack 'KERNELBASE!RaiseFailFastException+0x188', 'ntdll!KiUserExceptionDispatch+0x2e'
            '.exr 0000008d764ff4a8+4f0' = Get-Record 'c0000005 (Access violation)' $lateWrite 'Attempt to write to address 0000025d875cbfb4'
            '.cxr 0000008d764ff4a8' = $registers
        }
        Shown = $released + 'Attempt to write to address 0000025d875cbfb4'
    }
    'a .NET dump without an exception stream' = @{
        Opening = 'Loading Dump File'
        Answers = @{
            '.exr -1' = Get-Record '80000003 (Break instruction exception)' '0000000000000000'
            'kn 200' = Get-Stack 'faults!write_late+0x1a'
            '.exr 0000008d764fe100+4f0' = Get-Record 'c0000005 (Access violation)' $lateWrite
            '.cxr 0000008d764fe100' = $registers
        }
        Shown = $released + 'ExceptionCode: c0000005', '  00 faults!write_late+0x1a'
        Hidden = , '80000003'
    }
    'a .NET dump of a process that did not fault' = @{
        Opening = 'Loading Dump File'
        Answers = @{
            '.exr -1' = Get-Record '80000003 (Break instruction exception)' '0000000000000000'
            'kn 200' = Get-Stack 'ntdll!NtWaitForSingleObject+0x14'
            '~*kn 200' = "#  0  Id: 23e8.390 Suspend: 0`n" + ((Get-Stack 'ntdll!NtWaitForSingleObject+0x14') -join "`n")
        }
        Shown = 'The dump holds no exception', 'No heap block can be named', '  00 ntdll!NtWaitForSingleObject+0x14'
        Hidden = , '80000003'
    }
    'a debugger that cannot open the dump' = @{
        Opening = "Could not open dump file $secret"
        FailsAt = '.lines'
        Shown = @($incomplete)
        Hidden = $untrue
    }
    'a debugger that prints nothing' = @{ Opening = ''; FailsAt = '.lines'; Shown = @($incomplete); Hidden = $untrue }
    'a debugger that stops before the threads' = @{
        Answers = @{ '.exr -1' = Get-Record 'c0000005 (Access violation)' $lateWrite; 'kn 200' = Get-Stack 'tests!write_late+0x27' }
        FailsAt = '~*kn 200'
        Shown = $released + $incomplete + 'ExceptionCode: c0000005', '  00 tests!write_late+0x27'
        Hidden = $untrue
    }
    'a debugger that stops at the stack of the block' = @{
        Answers = @{ '.exr -1' = Get-Record 'c0000005 (Access violation)' $lateWrite; 'kn 200' = Get-Stack 'tests!write_late+0x27' }
        FailsAt = 'ln 7ff7b8261da3'
        Shown = $incomplete, 'Block 0000025d875cbfb0, 72 bytes, released', '  00 verifier!Free+0xa3', '  01 not read'
    }
    'an answer that the report cannot take' = @{
        Answers = @{
            '.exr -1' = Get-Record 'c0000005 (Access violation)' $lateWrite "Attempt to write to address ${secret}0000025d875cbfb4"
            'kn 200' = Get-Stack 'tests!write_late+0x27'
        }
        Shown = @('The report of this dump failed')
        Hidden = , 'incomplete'
        Ends = $true
    }
}
# Every other command can print registers, memory, the environment or the command line.
$allowed = '^(\.exr -1|\.exr [0-9a-f]+\+4f0|\.ecxr|\.cxr [0-9a-f]+|(~\*)?kn 200|lm|!heap -s|ln [0-9a-f]+)$'
$script = "$PSScriptRoot/../windows-page-heap.ps1"

function Set-Answers([string]$Name, [hashtable]$Case) {
    $env:KE_FAILS_AT = $Case.FailsAt
    $env:KE_ANSWERS = (New-Item -ItemType Directory "$work/$($Name -replace '\W', '-')").FullName
    $all = @{ opening = $Case.Opening ?? $withException; '.ecxr' = $registers; '~*kn 200' = $threads; lm = $modules
        'ln 7fffb6b49f2e' = Get-Nearest 'verifier!Allocate+0x36e'; 'ln 7ff7b8261d43' = Get-Nearest 'tests!take_damaged_block+0x13'
        'ln 7fffb6b4a1b3' = Get-Nearest 'verifier!Free+0xa3'; 'ln 7ff7b8261da3' = Get-Nearest 'tests!release_first+0x13' }
    foreach ($command in $Case.Answers.Keys) { $all[$command] = $Case.Answers[$command] }
    foreach ($command in $all.Keys) { Set-Content -LiteralPath "$env:KE_ANSWERS/$command" $all[$command] }
    (New-Item -ItemType Directory "$env:KE_ANSWERS/dumps").FullName
}

$faults = @()
try {
    foreach ($name in $cases.Keys) {
        $case = $cases[$name]
        $dumps = Set-Answers $name $case
        foreach ($process in $case.Ends ? (7, 8) : 7) { Copy-Item ($case.Dump ?? "$work/sample") "$dumps/tests.exe.$process.dmp" }
        $folder = "$env:KE_ANSWERS/crash-report"
        $printed = & $script -Report $folder -Dumps $dumps 2>&1 | Out-String
        $report = Get-Content "$folder/tests.exe.7.txt" -Raw
        if ($case.Ends -and (Get-Content "$folder/tests.exe.8.txt" -Raw) -ne $report.Replace('.7.dmp', '.8.dmp')) { $faults += "${name}: the next dump has no such report" }
        if ($env:KE_SHOW) { "## $name"; $printed }

        foreach ($text in $case.Shown) { if (-not $report.Contains($text)) { $faults += "${name}: the report lacks '$text'" } }
        $always = $case.Ends -or $case.FailsAt -in '.lines', '~*kn 200' ? @() : @('thread 0', '00007ff7`b8260000 00007ff7`b8406000   tests')
        foreach ($text in $always) { if (-not $report.Contains($text)) { $faults += "${name}: the report lacks '$text'" } }
        foreach ($text in "::notice::$($case.Ends ? 2 : 1) dump", 'crash-report') { if (-not $printed.Contains($text)) { $faults += "${name}: the log lacks '$text'" } }
        foreach ($text in @($secret, 'rax=') + @($case.Hidden)) {
            if ($text -and "$report$printed".Contains($text)) { $faults += "${name}: '$text' is public" }
        }
        $faults += Get-Content "$env:KE_ANSWERS/asked" -ErrorAction SilentlyContinue | Where-Object { $_ -notmatch $allowed } | ForEach-Object { "${name}: the debugger was asked for '$_'" }
    }

    $quiet = & $script -Report "$work/none" -Dumps "$work/no-such-folder" | Out-String
    if ($quiet -match '::notice::') { $faults += 'a job without a dump reports one' }

    $damage = $cases['a block that was damaged past its end']
    foreach ($row in @(
        @{ Name = 'names the block'; Damaged = '000001C4299DBFB0'; Leaves = "$work/sample"; Passes = $true }
        @{ Name = 'names another block'; Damaged = '000001C4299DBFC0'; Leaves = "$work/sample" }
        @{ Name = 'finds no dump'; Damaged = '000001C4299DBFB0'; Leaves = '' }
        @{ Name = 'cannot name a function'; Damaged = '000001C4299DBFB0'; Leaves = "$work/sample"; Answers = @{ 'ln 7ff7b8261d43' = 'no symbol' } }
        @{ Name = 'has no debugger'; Damaged = '000001C4299DBFB0'; Leaves = "$work/sample"; FailsAt = '.lines' }
        @{ Name = 'cannot read the dump'; Damaged = '000001C4299DBFB0'; Leaves = "$PSScriptRoot/page_heap_sample.py" }
    )) {
        $dumps = Set-Answers "check $($row.Name)" @{ Answers = $damage.Answers + ($row.Answers ?? @{}); FailsAt = $row.FailsAt }
        $env:KE_DAMAGED, $env:KE_LEAVES = $row.Damaged, $row.Leaves
        $passed = $true
        try { & $script -Check "$work/check.exe" -Dumps $dumps | Out-Null } catch { $passed = $false }
        if ($passed -ne [bool]$row.Passes) { $faults += "a report that $($row.Name): the check passed is $passed" }
        if (Get-ChildItem $dumps) { $faults += "a report that $($row.Name): the check leaves its dump behind" }
    }
} finally { Remove-Item -Recurse -Force $work }
$faults
if ($faults) { exit 1 }
"$($cases.Count) kinds of dump, each report names its block or says why there is none, and none shows what the process held"
