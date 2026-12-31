using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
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
using var device = new CppVulkanProvider().CreateHeadless().Device;
string deviceName = device.Capabilities.DeviceName;
if (!deviceName.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException($"Expected lavapipe, got {deviceName}");
string output = Environment.GetEnvironmentVariable("TIMING_OUTPUT") ?? throw new InvalidOperationException("No timing output folder.");
string themeFolder = Path.Combine(output, "fixture");
Directory.CreateDirectory(themeFolder);
CreateTheme(themeFolder);
foreach (int width in new[] { 2560, 3840 })
{
    Measure("grid", width, true);
    Measure("controls", width, false);
}
Directory.Delete(themeFolder, true);
return 0;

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

void Measure(string name, int width, bool grid)
{
    int height = width * 9 / 16;
    float scale = width / 1920f;
    using var themed = new CanvasBatchSurface(device, width, height);
    using var old = new CanvasBatchSurface(device, width, height);
    using var oldFont = old.Core.LoadDefaultFont(15 * scale);
    var library = new ThemeLibrary();
    library.Register("fixture", themeFolder);
    using var window = new ThemeWindow(themed.Batch, library, "fixture");
    window.BeginFrame(width, height, 1, 0, true);
    window.PendingPreparation?.GetAwaiter().GetResult();
    window.BeginFrame(width, height, 1, 0, true);
    var parts = new List<(Vector4 Bounds, string Style, string? Text, bool Icon, bool SoftText)>();
    if (grid)
    {
        for (int pane = 0; pane < 2; pane++)
        {
            float x = 410 + pane * 570;
            parts.Add((new(x, 145, 530, 650), pane == 0 ? "sample.panel.shadow" : "sample.panel", null, false, false));
            for (int i = 0; i < 65; i++)
            {
                string style = i % 4 == 1 ? "sample.frame" : i < 54 ? "sample.picture" : "sample.cell";
                parts.Add((new(x + 20 + i % 8 * 61, 210 + i / 8 * 59, 55, 53), style,
                    i % 2 == 1 ? "12" : null, i % 3 != 2 && i < 57, i % 4 == 3));
            }
        }
    }
    else
    {
        parts.Add((new(0, 0, 1920, 1080), "scrim", null, false, false));
        parts.Add((new(510, 170, 900, 700), "sample.panel", null, false, false));
        for (int i = 0; i < 28; i++)
        {
            string style = i < 15 ? "sample.frame" : i < 22 ? "sample.picture" : "sample.cell";
            parts.Add((new(560 + i % 2 * 420, 245 + i / 2 * 40, 365, 32), style, "Sample value", false, false));
        }
    }
    using var oldIcon = old.Core.CreateTexture([230, 150, 120, 210], 1, 1);
    using var newIcon = themed.Core.CreateTexture([230, 150, 120, 210], 1, 1);
    var oldParts = parts.Select(part => (
        Bounds: new Rect(part.Bounds.X * scale, part.Bounds.Y * scale, part.Bounds.Z * scale, part.Bounds.W * scale),
        part.Style, part.Icon,
        Button: new Button(new Rect(part.Bounds.X * scale, part.Bounds.Y * scale, part.Bounds.Z * scale, part.Bounds.W * scale),
            part.Text == null ? default(LocalizedText) : (LocalizedText)new StringId(part.Text), oldFont),
        Panel: new Panel(new Rect(part.Bounds.X * scale, part.Bounds.Y * scale, part.Bounds.Z * scale, part.Bounds.W * scale)))).ToArray();
    var layouts = parts.Select(_ => new ThemeTextLayout()).ToArray();
    void Today()
    {
        old.Batch.Begin();
        foreach (var part in oldParts)
        {
            if (part.Style == "scrim")
                old.Batch.Draw(old.White, part.Bounds, Color.FromBytes(0, 0, 0, 102));
            else if (part.Style.StartsWith("sample.panel", StringComparison.Ordinal)) part.Panel.Draw(old.Batch, old.White);
            else part.Button.Draw(old.Batch, old.White);
            if (part.Icon) old.Batch.Draw(oldIcon,
                new Rect(part.Bounds.X + 8 * scale, part.Bounds.Y + 8 * scale, 26 * scale, 26 * scale), Color.White);
        }
        old.Batch.End();
    }
    void New()
    {
        themed.Batch.Begin();
        if (!ThemeWindow.TryOpen(themed.Batch, out var frame)) throw new InvalidOperationException("Theme is absent.");
        var paint = frame.Paint.Boxes;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            bool panel = part.Style.StartsWith("sample.panel", StringComparison.Ordinal);
            if (panel)
            {
                if (i != 0 && grid) paint.EndWindow();
                paint.BeginWindow(part.Bounds);
            }
            var box = paint.BeginBox(part.Bounds, frame.Assets.Styles.Style(part.Style), StyleState.Rest, window: panel);
            if (part.Icon) paint.Content(box, newIcon.Handle,
                new Vector4(part.Bounds.X + 8, part.Bounds.Y + 8, 26, 26), new(0, 0, 1, 1), linear: true);
            if (part.Text is not null)
                frame.Paint.Text.Text(frame.Assets, box, frame.Assets.Styles.Text(part.SoftText ? "sample.soft" : "text.label"),
                    part.Text, part.Bounds, layouts[i], ThemeTextAnchor.Centre);
            paint.EndBox(box);
        }
        paint.EndWindow();
        themed.Batch.End();
    }
    const int passes = 4;
    string csv = Path.Combine(output, $"{name}-{width}.csv");
    new Timing(device, csv).Run([new("empty", old, () => { }, passes), new("today", old, Today, passes),
                                 new("new", themed, New, passes)], 13, 3);
    var samples = File.ReadLines(csv).Skip(1).Select(line => line.Split(','))
        .Where(columns => int.Parse(columns[1], CultureInfo.InvariantCulture) >= 0).ToArray();
    double Median(string variant) => samples.Where(row => row[0] == variant)
        .Select(row => double.Parse(row[4], CultureInfo.InvariantCulture)).Order().ElementAt(6);
    double blank = Median("empty");
    Console.WriteLine(FormattableString.Invariant($"{name} {width}x{height}: new/today = {(Median("new") - blank) / (Median("today") - blank):F2}x, 13 matched rounds"));
}

static void CreateTheme(string folder)
{
    const int extent = 32;
    var pixels = new byte[extent * extent * 4];
    for (int y = 0; y < extent; y++)
    for (int x = 0; x < extent; x++)
    {
        int edge = Math.Min(Math.Min(x, y), Math.Min(extent - 1 - x, extent - 1 - y));
        int index = (y * extent + x) * 4;
        pixels[index] = 170;
        pixels[index + 1] = 140;
        pixels[index + 2] = 95;
        pixels[index + 3] = (byte)(edge < 6 ? 80 : 0);
    }
    File.WriteAllBytes(Path.Combine(folder, "edge.png"), PngWriter.Encode(pixels, extent, extent));
    File.WriteAllText(Path.Combine(folder, "theme.json"), """
        {
          "format": 1,
          "extends": "plain",
          "pictures": {"edge": {"file": "edge.png", "parts": 9, "cut": [4,4,4,4]}, "tile": {"file": "edge.png"}},
          "texts": {"sample.soft": {"parent":"text.label", "shadow":{"offset":[1,2],"soft":2,"color":"#08090ab0"}}},
          "styles": {
            "sample.panel": {"parent":"window","rest":{"picture":"edge","light":{"name":"edge","opacity":0.4}}},
            "sample.panel.shadow": {"parent":"sample.panel","rest":{"shadow":{"offset":[0,4],"soft":10,"color":"#00000090"}}},
            "sample.cell": {"parent":"button","rest":{"fill":"#3f474f","border":"none"}},
            "sample.frame": {"parent":"sample.cell","rest":{"picture":"edge"}},
            "sample.picture": {"parent":"sample.cell","rest":{"picture":"tile","cover":{"name":"tile","opacity":0.3}}}
          }
        }
        """);
}
