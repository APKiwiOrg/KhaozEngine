namespace KhaozEngine.MapDoc.Storage;

/// <summary>A pinned patch producer whose reads can be reused with the declared storage proof.</summary>
internal interface IMapReusablePatchSource
{
    bool RequiresPayloadStamps { get; }
}
