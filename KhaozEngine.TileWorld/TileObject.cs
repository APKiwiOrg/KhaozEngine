namespace KhaozEngine.TileWorld;

/// <summary>An object anchored to a tile, placed in at most one region list at a time.</summary>
public sealed class TileObject : ITileListKeeper<string>
{
    internal TileObjectRows? Place { get; set; }
    internal int Slot { get; set; }
    private TileObjectValues? _values;

    /// <summary>Document-unique id, allocated once and never reused.</summary>
    public long Id { get; set { BeforeWrite(); if (field != value) Place?.Region.World?.ObjectIndexMayBeStale(); field = value; Changed(); } }
    /// <summary>Catalog archetype this instance is placed from.</summary>
    public string ArchetypeId { get; set { BeforeWrite(); field = value; Changed(); } } = "";
    /// <summary>World x of the footprint's SW tile.</summary>
    public int X { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>World z of the footprint's SW tile.</summary>
    public int Z { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>Plane the object stands on.</summary>
    public int Plane { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>Quarter turns clockwise from above, starting at west.</summary>
    public int Rotation { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>Free-form authoring tags, null when absent. Assigned arrays, ordinary lists and placed lists are copied.</summary>
    public TileList<string>? Tags
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            BeforeWrite();
            if (field is not null) Place?.Region.World?.NoteLeaving(field);
            if (TileList<string>.Exchange(ref field, value, this)) Changed();
        }
    }

    /// <summary>The anchor tile as one address.</summary>
    public TileCoord Coord => new(X, Z, Plane);

    /// <summary>An unplaced object with the same values, including its id, and its own tag list.</summary>
    public TileObject Copy() => new() { Id = Id, ArchetypeId = ArchetypeId, X = X, Z = Z, Plane = Plane, Rotation = Rotation, Tags = Tags };

    internal TileObjectValues MarkValues() =>
        _values ??= new(Id, ArchetypeId, X, Z, Plane, Rotation, TileTagValues.Mark(Tags));

    internal void PutBack(TileObjectValues values, TileList<string>? tags)
    {
        Id = values.Id;
        ArchetypeId = values.ArchetypeId;
        X = values.X;
        Z = values.Z;
        Plane = values.Plane;
        Rotation = values.Rotation;
        Tags = tags;
        if (ReferenceEquals(tags, values.Tags?.List)) _values = values;
    }

    private void BeforeWrite() => Place?.Region.BeforeWrite();

    void ITileListKeeper<string>.BeforeWrite() => BeforeWrite();

    private void Changed()
    {
        _values = null;
        Place?.ChangedAt(Slot);
    }

    void ITileListKeeper<string>.Changed() => Changed();
}

/// <summary>A named world tile position, placed in at most one region list at a time.</summary>
public sealed class TileMarker : ITileListKeeper<string>
{
    internal TileMarkerRows? Place { get; set; }
    internal int Slot { get; set; }
    private TileMarkerValues? _values;

    /// <summary>Document-unique name.</summary>
    public string Name { get; set { BeforeWrite(); field = value; Changed(); } } = "";
    /// <summary>World x of the marked tile.</summary>
    public int X { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>World z of the marked tile.</summary>
    public int Z { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>Plane the marker sits on.</summary>
    public int Plane { get; set { BeforeWrite(); field = value; Changed(); } }
    /// <summary>Free-form authoring tags, null when absent. Assigned arrays, ordinary lists and placed lists are copied.</summary>
    public TileList<string>? Tags
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            BeforeWrite();
            if (field is not null) Place?.Region.World?.NoteLeaving(field);
            if (TileList<string>.Exchange(ref field, value, this)) Changed();
        }
    }

    /// <summary>The marked tile as one address.</summary>
    public TileCoord Coord => new(X, Z, Plane);

    /// <summary>An unplaced marker with the same values and its own tag list.</summary>
    public TileMarker Copy() => new() { Name = Name, X = X, Z = Z, Plane = Plane, Tags = Tags };

    internal TileMarkerValues MarkValues() =>
        _values ??= new(Name, X, Z, Plane, TileTagValues.Mark(Tags));

    internal void PutBack(TileMarkerValues values, TileList<string>? tags)
    {
        Name = values.Name;
        X = values.X;
        Z = values.Z;
        Plane = values.Plane;
        Tags = tags;
        if (ReferenceEquals(tags, values.Tags?.List)) _values = values;
    }

    private void BeforeWrite() => Place?.Region.BeforeWrite();

    void ITileListKeeper<string>.BeforeWrite() => BeforeWrite();

    private void Changed()
    {
        _values = null;
        Place?.ChangedAt(Slot);
    }

    void ITileListKeeper<string>.Changed() => Changed();
}
