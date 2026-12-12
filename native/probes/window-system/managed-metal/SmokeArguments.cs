namespace KhaozEngine.Probes.MetalWindow;

sealed record PresentTimeSettings(bool Unprimed, bool CaptureRequested, bool ValidationOff);

readonly record struct SmokeArguments(string Provider, string Scenario, string Directory, PresentTimeSettings? Diagnostic)
{
    internal bool IsDiagnostic => Diagnostic is not null;
    internal bool ValidationOff => Diagnostic?.ValidationOff == true;

    internal string ReceiptName => Diagnostic is { } settings
        ? $"metal-{Provider}-{Scenario}-validation-{(ValidationOff ? "off" : "on")}" +
          $"-{(settings.Unprimed ? "unprimed" : "default")}-capture-{(settings.CaptureRequested ? "on" : "off")}.json"
        : $"metal-{Provider}-{Scenario}.json";

    internal bool MatchesValidationSetting(string? setting) => ValidationOff ? string.IsNullOrEmpty(setting) : setting == "1";

    internal static bool TryParse(string[] args, out SmokeArguments options)
    {
        options = default;
        if (args is ["cpp" or "managed", "retina-resize" or "in-flight-close", { Length: > 0 }])
        {
            options = new(args[0], args[1], args[2], null);
            return true;
        }
        if (args is not ["cpp" or "managed", "present-times", { Length: > 0 }, ..]) return false;

        bool unprimed = false, capture = true, validationOff = false;
        for (int i = 3; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--unprimed" when !unprimed: unprimed = true; break;
                case "--no-capture" when capture: capture = false; break;
                case "--validation-off" when !validationOff: validationOff = true; break;
                default: return false;
            }
        }
        options = new(args[0], args[1], args[2], new(unprimed, capture, validationOff));
        return true;
    }
}
