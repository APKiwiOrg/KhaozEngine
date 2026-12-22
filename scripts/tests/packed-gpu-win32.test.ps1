param([switch]$PreviousPackedWitness)

$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath "$PSScriptRoot/../../native/probes/window-system/windows-loader-witness.ps1" -Raw
# A Windows registry handle is sealed, so only the fixture's parameter type is substituted.
. ([scriptblock]::Create($source.Replace('[Microsoft.Win32.RegistryKey]$Key', '$Key')))

class RegistryFixture {
    [System.Collections.Specialized.OrderedDictionary]$Entries
    [string]$FailRead

    RegistryFixture() {
        $this.Entries = [ordered]@{
            'old.json' = @{ Value = 'placeholder'; Kind = [Microsoft.Win32.RegistryValueKind]::String }
            'other.json' = @{ Value = 0; Kind = [Microsoft.Win32.RegistryValueKind]::DWord }
        }
    }

    [string[]] GetValueNames() { return [string[]]@($this.Entries.Keys) }

    [object] GetValue([string]$Name, [object]$Default, [Microsoft.Win32.RegistryValueOptions]$Options) {
        if ($Name -eq $this.FailRead) { throw [IO.IOException]::new('Fixture snapshot interrupted') }
        return $this.Entries[$Name].Value
    }

    [Microsoft.Win32.RegistryValueKind] GetValueKind([string]$Name) { return $this.Entries[$Name].Kind }

    [void] SetValue([string]$Name, [object]$Value, [Microsoft.Win32.RegistryValueKind]$Kind) {
        $this.Entries[$Name] = @{ Value = $Value; Kind = $Kind }
    }

    [void] DeleteValue([string]$Name, [bool]$ThrowOnMissingValue) { $this.Entries.Remove($Name) }
}

$failures = [System.Collections.Generic.List[string]]::new()
function Assert-Equal($Expected, $Actual, [string]$Case) {
    if ($Expected -cne $Actual) { $failures.Add($Case) }
}

function Assert-RegistryRestored($Expected, $Actual, [string]$Case) {
    Assert-Equal $Expected.Count $Actual.Count "$Case count"
    foreach ($name in $Expected.Keys) {
        Assert-Equal $Expected[$name].Value $Actual[$name].Value "$Case value for $name"
        Assert-Equal $Expected[$name].Kind $Actual[$name].Kind "$Case kind for $name"
    }
}

$target = 'target.json'
$key = [RegistryFixture]::new()
$key.SetValue($target, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
$initial = [ordered]@{}
foreach ($name in $key.Entries.Keys) { $initial[$name] = $key.Entries[$name] }
$key.FailRead = 'other.json'
try {
    Invoke-WithVulkanManifest $key $target { throw 'An incomplete snapshot admitted the action' }
    $failures.Add('Snapshot failure was swallowed')
} catch [IO.IOException] { }
Assert-RegistryRestored $initial $key.Entries 'Interrupted snapshot'

$key = [RegistryFixture]::new()
$key.SetValue($target, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
$observed = @{}
try {
    Invoke-WithVulkanManifest $key $target {
        $observed.Target = $key.Entries[$target].Value
        $observed.Other = $key.Entries['other.json'].Value
        throw [InvalidOperationException]::new('Fixture action failed')
    }
    $failures.Add('Action failure was swallowed')
} catch [InvalidOperationException] { }
Assert-Equal 0 $observed.Target 'Existing target was active inside the action'
Assert-Equal 1 $observed.Other 'Other manifest was disabled inside the action'
Assert-RegistryRestored $initial $key.Entries 'Action failure'

$key = [RegistryFixture]::new()
$initial.Remove($target)
$observed = @{}
Invoke-WithVulkanManifest $key $target { $observed.Target = $key.Entries[$target].Value }
Assert-Equal 0 $observed.Target 'New target was active inside the action'
Assert-RegistryRestored $initial $key.Entries 'New target cleanup'

$temp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $driver = 'C:\profile\icd.json'
    $driverLibrary = 'C:\profile\driver.dll'
    $layer = 'C:\profile\validation.json'
    $layerLibrary = 'C:\profile\validation.dll'
    $discovery = "DRIVER: Found ICD manifest file $driver, version 1.0.0"
    $completion = 'loader-witness=observed driver-id=13'
    $complete = @(
        $discovery
        'DRIVER: Using "Vulkan fixture" with driver: "C:\profile\driver.dll"'
        'LAYER: Insert instance layer "VK_LAYER_KHRONOS_validation" (C:\profile\validation.dll)'
        "LAYER: Manifest:   $layer"
        $completion
    ) -join "`n"
    $witness = Join-Path $temp 'loader-witness.log'
    foreach ($case in @(
        @{ Name = 'Complete witness'; Log = $complete; Expected = $true }
        @{ Name = 'Missing witness'; Log = $complete.Replace("`n$completion", ''); Expected = $false }
        @{ Name = 'Mismatched layer manifest'; Log = $complete.Replace($layer, 'C:\profile\other.json'); Expected = $false }
    )) {
        Set-Content -LiteralPath $witness -Value $case.Log
        $actual = if ($PreviousPackedWitness) {
            Test-DriverManifest (Get-Content -LiteralPath $witness -Raw) $driver
        } else {
            Test-LoaderWitness $witness $driver $driverLibrary $layer $layerLibrary
        }
        Assert-Equal $case.Expected $actual $case.Name
    }
} finally {
    Remove-Item -LiteralPath $temp -Recurse
}

if ($failures.Count) { throw ($failures -join "`n") }
'Passed three registry and three loader witness cases.'
