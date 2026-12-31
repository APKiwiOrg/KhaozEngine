# KhaozEngine.Content

Game-agnostic content tooling for KhaozEngine games. Load typed config from embedded-resource or disk
JSON (`ConfigLoader.Load<T>`), and validate JSON against JSON Schema (`JsonSchemaValidator`). Ships a
bundled `KhaozEngine.Content.Validator` tool and a `buildTransitive` target that validates a consumer's
`Data/` directory against its schemas at build time when `KhaozContentDataDir` is set. Pure .NET with
`JsonSchema.Net` schema validation.

The validator is bundled inside this package and is not a separate consumer package.

## Several instances of one schema

`JsonSchemaValidator.Validate` builds the schema on every call, which costs far more than checking a small instance.
Build it once for a loop:

```csharp
PreparedJsonSchema schema = JsonSchemaValidator.Prepare(File.ReadAllText("item.schema.json"));
foreach (string json in items)
{
    ValidationReport report = schema.Validate(json);
}
```

The reports are the ones that `JsonSchemaValidator.Validate` gives, in the same order, as long as every `$ref` of the
schema resolves when it is built. A reference that resolves only while an instance is checked stays resolved, so a later
report can differ from the one of a fresh schema. A schema that does not build gives its `invalid schema:` report for
every instance, and malformed instance JSON still throws `JsonException`. Each prepared
schema has its own registry, so two schemas may carry the same `$id`. The engine keeps no cache of them, the instance
lives as long as the caller holds it.

A `PreparedJsonSchema` is not thread safe. Several threads may use it one after the other but never at the same time, so
give each parallel worker its own.

## Schema findings

`JsonSchemaValidator.Validate(instanceJson, schemaJson)` returns `ValidationReport`. Its positional
`ValidationReport(bool IsValid, IReadOnlyList<string> Errors)` constructor and developer-facing `Errors`
strings remain available. Inspect `Findings` for structured failures. It is empty by default, on successful
validation and when the schema cannot be parsed. Malformed instance JSON still throws `JsonException`.

Each immutable, engine-owned `JsonSchemaFinding` carries `InstanceLocation` as a JSON Pointer (empty for the
root), the failing `Keyword` when known, and the decoded `PropertyName` when that location addresses an object
property. Array elements and the root have no property name. A missing required property is not inferred from
error prose, so its finding addresses the containing object. For an unknown property refused by
`additionalProperties`, the location includes that property and the keyword is `additionalProperties`.
No schema-library evaluation objects escape this API.

Setting `ValidationReport.Findings` copies the collection into an owned read-only snapshot. Neither changing
the supplied collection nor casting the exposed collection can change the report's findings.
