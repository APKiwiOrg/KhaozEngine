namespace KhaozEngine.Probes.MetalWindow;

readonly record struct SmokeArguments(string Provider, string Scenario, string Directory, bool ValidationOff)
{
    internal bool IsDiagnostic => Scenario == "present-times";

    internal string ReceiptName => IsDiagnostic
        ? $"metal-{Provider}-{Scenario}-validation-{(ValidationOff ? "off" : "on")}.json"
        : $"metal-{Provider}-{Scenario}.json";

    internal bool MatchesValidationSetting(string? setting) => ValidationOff ? string.IsNullOrEmpty(setting) : setting == "1";

    internal static bool TryParse(string[] args, out SmokeArguments options)
    {
        if (args is ["cpp" or "managed", "retina-resize" or "in-flight-close" or "present-times", { Length: > 0 }])
        {
            options = new(args[0], args[1], args[2], false);
            return true;
        }
        if (args is ["cpp" or "managed", "present-times", { Length: > 0 }, "--validation-off"])
        {
            options = new(args[0], args[1], args[2], true);
            return true;
        }
        options = default;
        return false;
    }
}
