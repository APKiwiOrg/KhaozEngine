using System.IO;
using System.Text.Json;
using KhaozEngine.Serialization;

namespace KhaozEngine.Content;

/// <summary>Validates JSON instances against JSON Schema (via Json.Schema / JsonSchema.Net).
/// Instances and schemas are parsed with the engine JSONC policy (<see cref="Jsonc"/>), so data files may carry
/// comments and trailing commas.</summary>
public static class JsonSchemaValidator
{
    /// <summary>Builds a schema once for checking several instances. A schema that does not build gives the same invalid
    /// report for every instance.</summary>
    public static PreparedJsonSchema Prepare(string schemaJson) => new(schemaJson);

    /// <summary>Validates one instance JSON string. A schema that does not build comes back as an invalid report whose
    /// single error names the schema problem.</summary>
    public static ValidationReport Validate(string instanceJson, string schemaJson) => Prepare(schemaJson).Validate(instanceJson);

    /// <summary>Validates every <c>*.json</c> in <paramref name="dataDir"/> against the schema named by its
    /// <c>$schema</c> property (a path relative to <paramref name="dataDir"/>, e.g. "schemas/x.schema.json").
    /// Logs results to <paramref name="log"/>. Returns true iff all schema'd files pass; files without a
    /// <c>$schema</c> are warned and skipped. Every failure mode is per file and the sweep runs to the end: a
    /// missing schema, an instance that does not parse, a schema that does not parse, and a failed validation all
    /// log a FAIL line and move on.</summary>
    public static bool ValidateDirectory(string dataDir, TextWriter log)
    {
        if (!Directory.Exists(dataDir))
        {
            log.WriteLine($"FAIL  data directory not found: {dataDir}");
            return false;
        }

        bool allValid = true;
        foreach (string jsonFile in Directory.EnumerateFiles(dataDir, "*.json"))
        {
            string fileName = Path.GetFileName(jsonFile);
            string json = File.ReadAllText(jsonFile);

            string? schemaRef;
            try { schemaRef = Jsonc.ParseNode(json)?["$schema"]?.GetValue<string>(); }
            catch (JsonException ex) { log.WriteLine($"FAIL  {fileName}: invalid JSON -- {ex.Message}"); allValid = false; continue; }

            if (string.IsNullOrWhiteSpace(schemaRef)) { log.WriteLine($"WARN  {fileName}: no $schema, skipping"); continue; }

            string schemaPath = Path.Combine(dataDir, schemaRef);
            if (!File.Exists(schemaPath)) { log.WriteLine($"FAIL  {fileName}: schema not found at {schemaRef}"); allValid = false; continue; }

            ValidationReport report = Validate(json, File.ReadAllText(schemaPath));
            if (report.IsValid)
            {
                log.WriteLine($"OK    {fileName}");
            }
            else
            {
                allValid = false;
                log.WriteLine($"FAIL  {fileName}:");
                foreach (string e in report.Errors) log.WriteLine($"        {e}");
            }
        }
        return allValid;
    }
}
