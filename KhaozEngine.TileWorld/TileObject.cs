namespace KhaozEngine.TileWorld;

/// <summary>An object anchored to a tile, placed in at most one region list at a time.</summary>
public sealed class TileObject : ITileListKeeper<string>
{
    internal TileObjectRows? Place { get; set; }

    /// <summary>Document-unique id, allocated once and never reused.</summary>
    public long Id { get; set { field = value; Place?.Changed(); } }
    /// <summary>Catalog archetype this instance is placed from.</summary>
    public string ArchetypeId { get; set { field = value; Place?.Changed(); } } = "";
    /// <summary>World x of the footprint's SW tile.</summary>
    public int X { get; set { field = value; Place?.Changed(); } }
    /// <summary>World z of the footprint's SW tile.</summary>
    public int Z { get; set { field = value; Place?.Changed(); } }
    /// <summary>Plane the object stands on.</summary>
    public int Plane { get; set { field = value; Place?.Changed(); } }
    /// <summary>Quarter turns clockwise from above, starting at west.</summary>
    public int Rotation { get; set { field = value; Place?.Changed(); } }
    /// <summary>Free-form authoring tags, null when absent. Assigned arrays, ordinary lists and placed lists are copied.</summary>
    public TileList<string>? Tags { get; set { if (TileList<string>.Exchange(ref field, value, this)) Place?.Changed(); } }

    /// <summary>The anchor tile as one address.</summary>
    public TileCoord Coord => new(X, Z, Plane);

    /// <summary>An unplaced object with the same values, including its id, and its own tag list.</summary>
    public TileObject Copy() => new() { Id = Id, ArchetypeId = ArchetypeId, X = X, Z = Z, Plane = Plane, Rotation = Rotation, Tags = Tags };

    void ITileListKeeper<string>.Changed() => Place?.Changed();
}

/// <summary>A named world tile position, placed in at most one region list at a time.</summary>
public sealed class TileMarker : ITileListKeeper<string>
{
    internal TileMarkerRows? Place { get; set; }

    /// <summary>Document-unique name.</summary>
    public string Name { get; set { field = value; Place?.Changed(); } } = "";
    /// <summary>World x of the marked tile.</summary>
    public int X { get; set { field = value; Place?.Changed(); } }
    /// <summary>World z of the marked tile.</summary>
    public int Z { get; set { field = value; Place?.Changed(); } }
    /// <summary>Plane the marker sits on.</summary>
    public int Plane { get; set { field = value; Place?.Changed(); } }
    /// <summary>Free-form authoring tags, null when absent. Assigned arrays, ordinary lists and placed lists are copied.</summary>
    public TileList<string>? Tags { get; set { if (TileList<string>.Exchange(ref field, value, this)) Place?.Changed(); } }

    /// <summary>The marked tile as one address.</summary>
    public TileCoord Coord => new(X, Z, Plane);

    /// <summary>An unplaced marker with the same values and its own tag list.</summary>
    public TileMarker Copy() => new() { Name = Name, X = X, Z = Z, Plane = Plane, Tags = Tags };

    void ITileListKeeper<string>.Changed() => Place?.Changed();
}
