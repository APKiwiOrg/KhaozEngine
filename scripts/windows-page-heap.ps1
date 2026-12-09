param(
    [string]$Image,
    [ValidateSet('full', 'standard')][string]$Heap = 'full',
    [string]$Report,
    [string[]]$Symbols = @(),
    [Parameter(Mandatory)][string[]]$Dumps
)

$ErrorActionPreference = 'Stop'
$cdb = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/Debuggers/x64/cdb.exe'
if (-not (Test-Path -LiteralPath $cdb -PathType Leaf)) { throw "The console debugger is missing at $cdb" }

if ($Image) {
    $options = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$Image"
    New-Item -Path $options -Force | Out-Null
    Set-ItemProperty -Path $options -Name GlobalFlag -Type DWord -Value 0x02000000
    # Bit 0 guards every allocation with its own page. Without it the heap checks each block when it is freed.
    Set-ItemProperty -Path $options -Name PageHeapFlags -Type DWord -Value ($Heap -eq 'full' ? 0x3 : 0x2)
    $folder = (New-Item -ItemType Directory -Force $Dumps[0]).FullName
    $local = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$Image"
    New-Item -Path $local -Force | Out-Null
    Set-ItemProperty -Path $local -Name DumpFolder -Type ExpandString -Value $folder
    Set-ItemProperty -Path $local -Name DumpType -Type DWord -Value 2
    Set-ItemProperty -Path $local -Name DumpCount -Type DWord -Value 4
    Get-PSDrive -PSProvider FileSystem | Format-Table Name, Used, Free
    return
}

if (-not $Report) { throw 'Pass -Image to arm page heap or -Report to read the dumps' }
New-Item -ItemType Directory -Force $Report | Out-Null
$search = (@("srv*$env:RUNNER_TEMP\symbols*https://msdl.microsoft.com/download/symbols") + $Symbols) -join ';'
# The test platform keeps a second copy of each dump beside its attachments.
$files = @($Dumps | Where-Object { Test-Path -LiteralPath $_ } |
    ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -Filter '*.dmp' } |
    Group-Object Name, Length | ForEach-Object { $_.Group[0] })
"Found $($files.Count) dump(s)"
foreach ($file in $files) {
    $text = Join-Path $Report "$($file.BaseName).txt"
    "== $($file.FullName), $($file.Length) bytes" | Tee-Object -FilePath $text
    $context = '.exr -1; .ecxr'
    # A .NET crash dump carries no exception stream. The dispatcher frame holds the context and, 0x4f0 above it, the record.
    $stacks = & $cdb -z $file.FullName -y $search -c '~*kn 200; q' 2>&1 | Out-String
    if ($stacks -match '(?m)^[0-9a-f]+ ([0-9a-f`]+) [0-9a-f`]+\s+ntdll!KiUserExceptionDispatch') {
        $frame = $Matches[1] -replace '`', ''
        $context = ".exr $frame+4f0; .cxr $frame"
    }
    $fault = & $cdb -z $file.FullName -y $search -c "$context; q" 2>&1 | Out-String
    $commands = ".lines; $context; r; kn 200"
    if ($fault -match 'Attempt to \w+ (?:from |to )?address ([0-9a-f`]+)') {
        $commands += "; !heap -p -a $($Matches[1] -replace '`', '')"
    }
    & $cdb -z $file.FullName -y $search -c "$commands; !analyze -v; ~*kn 60; lm; q" 2>&1 |
        Tee-Object -FilePath $text -Append
}
