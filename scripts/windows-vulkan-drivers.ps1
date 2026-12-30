# One pinned download of a setup script, read from its Receive-VerifiedArchive call, so a pin lives in one place.
function Get-PinnedDownload {
    param([string]$Script, [string]$Name)
    $tree = [System.Management.Automation.Language.Parser]::ParseFile($Script, [ref]$null, [ref]$null)
    $calls = $tree.FindAll({ param($node)
        $node -is [System.Management.Automation.Language.CommandAst] -and
        $node.GetCommandName() -eq 'Receive-VerifiedArchive' }, $true)
    $found = @($calls | Where-Object { $_.CommandElements[2].Value -eq $Name })
    if ($found.Count -ne 1) { throw "Expected one pinned download of $Name in $Script" }
    @{ Uri = $found[0].CommandElements[1].Value; Sha256 = $found[0].CommandElements[3].Value }
}

# Every place the pinned loader takes a driver from in an elevated process. It never reads drivers from the user's Khronos key.
# https://github.com/KhronosGroup/Vulkan-Loader/blob/v1.4.363/loader/loader_windows.c
function Get-RegisteredVulkanDriver {
    param([Parameter(Mandatory)]$Machine, [Parameter(Mandatory)]$User)
    foreach ($path in 'SOFTWARE\Khronos\Vulkan\Drivers', 'SOFTWARE\Khronos\Vulkan\LoaderSettings') {
        $key = $Machine.OpenSubKey($path)
        if ($key) { $key.GetValueNames() | ForEach-Object { "HKLM\$path $_" } }
    }
    # Display adapters and their software components.
    foreach ($class in '{4d36e968-e325-11ce-bfc1-08002be10318}', '{5c4c3332-344d-483c-8739-259e934c9cc8}') {
        $path = "SYSTEM\CurrentControlSet\Control\Class\$class"
        $devices = $Machine.OpenSubKey($path)
        if (-not $devices) { continue }
        foreach ($name in @($devices.GetSubKeyNames()) -match '^\d{4}$') {
            $devices.OpenSubKey($name).GetValue('VulkanDriverName') | Where-Object { $_ } |
                ForEach-Object { "HKLM\$path\$name $_" }
        }
    }
    # Microsoft's mapping layers package brings Vulkan on Direct3D 12.
    $packages = $User.OpenSubKey(
        'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages')
    if ($packages) { @($packages.GetSubKeyNames()) -match '^Microsoft\.D3DMappingLayers_' }
}

function Assert-NoVulkanDriver {
    param([Parameter(Mandatory)]$Machine, [Parameter(Mandatory)]$User)
    $found = @(Get-RegisteredVulkanDriver $Machine $User)
    if ($found) { throw "Another Vulkan driver is registered: $($found -join '; ')" }
}

# lavapipe 25.2.5 with LLVM 21.1.4 draws wrong with AVX-512 on the Intel Xeon 8573C. "avx" leaves out AVX-512 only.
# https://github.com/APKiwiOrg/KhaozEngine/issues/2337
function Disable-DriverAvx512 {
    param([scriptblock]$OpenDriver = { vulkaninfo --summary })
    $env:GALLIUM_OVERRIDE_CPU_CAPS = 'avx'
    if ($env:GITHUB_ENV) {
        'GALLIUM_OVERRIDE_CPU_CAPS=avx' | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
    }
    $env:GALLIUM_DUMP_CPU = 'true'
    try { $output = & $OpenDriver } finally { Remove-Item Env:GALLIUM_DUMP_CPU }
    $features = @($output | Select-String '^util_cpu_caps\.has_((?:avx|f16c)\w*) = (\d)' |
        ForEach-Object { "$($_.Matches[0].Groups[1])=$($_.Matches[0].Groups[2])" } | Select-Object -Unique)
    if ($features -notcontains 'avx512f=0') { throw "The Vulkan driver did not leave out AVX-512: $features" }
    "The Vulkan driver uses $features"
}
