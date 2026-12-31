using System.Diagnostics;
using KhaozEngine.Tests.Render3D;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
const string drivers = "/usr/share/vulkan/icd.d";
if (args.Length == 0)
{
    string? driver = FindSoftwareDriver();
    if (driver is null)
    {
        Run("sudo", ["apt-get", "-q", "update"]);
        Run("sudo", ["apt-get", "-qy", "install", "--no-install-recommends", "mesa-vulkan-drivers", "libvulkan1"]);
        driver = FindSoftwareDriver() ?? throw new InvalidOperationException("Mesa lavapipe ICD was not installed.");
    }
    var start = new ProcessStartInfo("dotnet");
    start.ArgumentList.Add(typeof(Program).Assembly.Location);
    start.ArgumentList.Add("--driver-ready");
    start.Environment["VK_DRIVER_FILES"] = driver;
    start.Environment["VK_ICD_FILENAMES"] = driver;
    start.Environment["KHAOZ_NATIVE_VULKAN_LOADER"] = "libvulkan.so.1";
    using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Vulkan benchmark.");
    child.WaitForExit();
    return child.ExitCode;
}
string output = Environment.GetEnvironmentVariable("TIMING_OUTPUT") ?? ".";
Directory.CreateDirectory(output);
int difference;
using (var device = new KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppVulkanProvider().CreateHeadless().Device)
    difference = QuadPictures.Run(device, Path.Combine(output, "quad-parity.txt"));
Console.WriteLine($"Canvas piece parity over 2304 scenes: maximum channel delta {difference}/255.");
var probe = new SoftwareUiTimingProbe(Console.WriteLine);
foreach (int width in new[] { 1920, 2560, 3840 })
{
    probe.ReportSoftwareUiRatio(width, true);
    if (width != 1920) probe.ReportSoftwareUiRatio(width, false);
}
return difference > 1 ? 1 : 0;

string? FindSoftwareDriver() =>
    Directory.Exists(drivers) ? Directory.EnumerateFiles(drivers, "lvp_icd*.json").SingleOrDefault() : null;

static void Run(string command, string[] arguments)
{
    var start = new ProcessStartInfo(command);
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    using Process process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {command}.");
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException($"{command} exited {process.ExitCode}.");
}
