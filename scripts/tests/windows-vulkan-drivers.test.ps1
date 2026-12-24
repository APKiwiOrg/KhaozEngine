$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../windows-vulkan-drivers.ps1"

class KeyFixture {
    [hashtable]$Keys = @{}
    [hashtable]$Values = @{}

    [KeyFixture] OpenSubKey([string]$Path) {
        $key = $this
        foreach ($part in $Path.Split('\')) {
            if (-not $key.Keys.ContainsKey($part)) { return $null }
            $key = $key.Keys[$part]
        }
        return $key
    }

    [KeyFixture] Add([string]$Path) {
        $key = $this
        foreach ($part in $Path.Split('\')) {
            if (-not $key.Keys.ContainsKey($part)) { $key.Keys[$part] = [KeyFixture]::new() }
            $key = $key.Keys[$part]
        }
        return $key
    }

    [string[]] GetSubKeyNames() { return [string[]]@($this.Keys.Keys) }
    [string[]] GetValueNames() { return [string[]]@($this.Values.Keys) }
    [object] GetValue([string]$Name) { return $this.Values[$Name] }
}

$khronos = 'SOFTWARE\Khronos\Vulkan'
$display = 'SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}'
$component = 'SYSTEM\CurrentControlSet\Control\Class\{5c4c3332-344d-483c-8739-259e934c9cc8}'
$packages = 'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages'
$cases = [ordered]@{
    'an empty registry' = @{ Refused = $false; Arrange = { } }
    'keys without a driver' = @{ Refused = $false; Arrange = {
        $machine.Add("$khronos\Drivers") | Out-Null
        $machine.Add("$khronos\ExplicitLayers").Values['C:\layer.json'] = 0
        $machine.Add("$display\0000").Values['DriverDesc'] = 'Microsoft Hyper-V Video'
        $machine.Add("$display\Properties").Values['VulkanDriverName'] = 'C:\unread.json'
        $user.Add("$packages\Microsoft.WindowsTerminal_1.0_x64__8wekyb3d8bbwe") | Out-Null
    } }
    'the machine driver key' = @{ Refused = $true; Arrange = { $machine.Add("$khronos\Drivers").Values['C:\other.json'] = 0 } }
    'the machine loader settings' = @{ Refused = $true; Arrange = {
        $machine.Add("$khronos\LoaderSettings").Values['C:\vk_loader_settings.json'] = 0 } }
    'a display adapter' = @{ Refused = $true; Arrange = {
        $machine.Add("$display\0001").Values['VulkanDriverName'] = 'C:\adapter.json' } }
    'a software component' = @{ Refused = $true; Arrange = {
        $machine.Add("$component\0003").Values['VulkanDriverName'] = [string[]]@('C:\component.json') } }
    'the mapping layers package' = @{ Refused = $true; Arrange = {
        $user.Add("$packages\Microsoft.D3DMappingLayers_1.2404.1.0_x64__8wekyb3d8bbwe") | Out-Null } }
}
$failures = [System.Collections.Generic.List[string]]::new()
foreach ($name in $cases.Keys) {
    $machine, $user = [KeyFixture]::new(), [KeyFixture]::new()
    . $cases[$name].Arrange
    $refused = $false
    try { Assert-NoVulkanDriver $machine $user } catch { $refused = $true }
    if ($refused -ne $cases[$name].Refused) { $failures.Add("$name, refused: $refused") }
}
if ($failures.Count) { throw ($failures -join "`n") }
"Passed $($cases.Count) driver registration cases."
