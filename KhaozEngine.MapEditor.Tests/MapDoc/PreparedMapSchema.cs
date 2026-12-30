using KhaozEngine.Content;
using KhaozEngine.MapDoc;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>The published document schema, prepared once for the cases of one test class, which run one after the other.</summary>
public sealed class PreparedMapSchema
{
    public PreparedJsonSchema Document { get; } = JsonSchemaValidator.Prepare(MapDocumentSchema.GetJson());
}
