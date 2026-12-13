function Get-ManifestLibrary {
    param([string]$Manifest, [string]$Section)
    $document = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    $library = $document.$Section.library_path
    if (-not $library) { throw "No library path in $Manifest" }
    [IO.Path]::GetFullPath($library, (Split-Path -Parent $Manifest))
}

function Invoke-WithVulkanManifest {
    param([Microsoft.Win32.RegistryKey]$Key, [string]$RegistryManifest, [scriptblock]$Action)
    $previous = @{}
    foreach ($name in $Key.GetValueNames()) {
        $previous[$name] = @{
            Value = $Key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            Kind = $Key.GetValueKind($name)
        }
    }
    try {
        foreach ($name in $previous.Keys) {
            $Key.SetValue($name, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        $Key.SetValue($RegistryManifest, 0, [Microsoft.Win32.RegistryValueKind]::DWord)
        & $Action
    } finally {
        if (-not $previous.ContainsKey($RegistryManifest)) { $Key.DeleteValue($RegistryManifest, $false) }
        foreach ($name in $previous.Keys) {
            $Key.SetValue($name, $previous[$name].Value, $previous[$name].Kind)
        }
    }
}

function Test-DriverManifest {
    param([string]$Log, [string]$Expected)
    $found = @([regex]::Matches($Log, '(?im)Found ICD manifest file (.+?), version [^\r\n]+') |
        ForEach-Object { $_.Groups[1].Value.Replace('/', '\') } | Sort-Object -Unique)
    return $found.Count -eq 1 -and $found[0] -eq $Expected
}

function Test-LoaderWitness {
    param([string]$Transcript, [string]$DriverManifest, [string]$DriverLibrary,
        [string]$LayerManifest, [string]$LayerLibrary)
    $log = (Get-Content -LiteralPath $Transcript -Raw).Replace('/', '\')
    $driver = [regex]::Escape($DriverLibrary)
    $layer = [regex]::Escape($LayerLibrary)
    $manifest = [regex]::Escape($LayerManifest)
    return (Test-DriverManifest $log $DriverManifest) -and
        $log -match "(?im)Using `"[^\r\n]+`" with driver: `"$driver`"\s*$" -and
        $log -match "(?im)Insert instance layer `"VK_LAYER_KHRONOS_validation`" \($layer\)\s*$" -and
        $log -match "(?im)Manifest:\s+$manifest\s*$" -and
        $log -match '(?m)^loader-witness=observed driver-id=\d+\s*$'
}
