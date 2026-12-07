function Get-ManifestLibrary {
    param([string]$Manifest, [string]$Section)
    $document = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    $library = $document.$Section.library_path
    if (-not $library) { throw "No library path in $Manifest" }
    [IO.Path]::GetFullPath($library, (Split-Path -Parent $Manifest))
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
