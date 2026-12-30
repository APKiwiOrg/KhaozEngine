using System;
using System.Collections.Generic;
using System.Text.Json;
using Json.Schema;
using KhaozEngine.Serialization;

namespace KhaozEngine.Content;

/// <summary>A JSON Schema built once by <see cref="JsonSchemaValidator.Prepare"/> for checking any number of instances.
/// It is not thread safe, so one thread at a time may use an instance.</summary>
public sealed class PreparedJsonSchema
{
    readonly JsonSchema? _schema;
    readonly string? _refusal;

    internal PreparedJsonSchema(string schemaJson)
    {
        try
        {
            // The global registry refuses a second schema with the same $id, so every schema gets its own.
            _schema = JsonSchema.FromText(schemaJson, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        }
        catch (Exception ex)
        {
            // Broken text raises JsonException and a malformed keyword raises other types. Both are errors in a data file.
            _refusal = $"invalid schema: {ex.Message}";
        }
    }

    /// <summary>Validates one instance JSON string with the report that <see cref="JsonSchemaValidator.Validate"/> gives.</summary>
    public ValidationReport Validate(string instanceJson)
    {
        if (_schema is null) return new ValidationReport(false, new[] { _refusal! });
        using JsonDocument doc = Jsonc.ParseDocument(instanceJson);
        EvaluationResults result = _schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (result.IsValid) return new ValidationReport(true, Array.Empty<string>());

        var errors = new List<string>();
        if (result.Details is not null)
        {
            foreach (EvaluationResults detail in result.Details)
            {
                if (detail.IsValid || detail.Errors is null) continue;
                foreach (KeyValuePair<string, string> error in detail.Errors)
                    errors.Add($"{detail.InstanceLocation}: {error.Value}");
            }
        }
        if (errors.Count == 0) errors.Add("schema validation failed");
        var findings = new List<JsonSchemaFinding>();
        CollectFindings(result, doc.RootElement, findings);
        return new ValidationReport(false, errors) { Findings = findings };
    }

    static void CollectFindings(EvaluationResults result, JsonElement instance, List<JsonSchemaFinding> findings)
    {
        if (result.IsValid) return;
        if (result.Errors is not null)
        {
            string? propertyName = null;
            if (result.InstanceLocation.SegmentCount > 0 && result.InstanceLocation.GetParent() is { } parent &&
                parent.Evaluate(instance) is { ValueKind: JsonValueKind.Object })
                propertyName = result.InstanceLocation.GetSegment(result.InstanceLocation.SegmentCount - 1).ToString()
                    .Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            foreach (string errorKeyword in result.Errors.Keys)
            {
                string? keyword = errorKeyword;
                // A false subschema has no keyword of its own. The owning additionalProperties applicator
                // is known from the evaluation path, never from the error's prose.
                if (keyword is "false" or "")
                    keyword = result.EvaluationPath.SegmentCount > 0 &&
                        result.EvaluationPath.GetSegment(result.EvaluationPath.SegmentCount - 1).Equals("additionalProperties")
                        ? "additionalProperties" : null;
                findings.Add(new JsonSchemaFinding(result.InstanceLocation.ToString(), keyword, propertyName));
            }
        }
        if (result.Details is not null)
            foreach (EvaluationResults detail in result.Details) CollectFindings(detail, instance, findings);
    }
}
