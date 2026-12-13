using System;
using System.Collections.Generic;
using KhaozEngine.App;

namespace KhaozEngine.Showcase;

public enum ShowcaseRoomRefusal { MissingRoom }

public sealed class ShowcaseRoomException(string prefix)
    : InvalidOperationException($"No Showcase room matches '{prefix}'.")
{
    public ShowcaseRoomRefusal Reason => ShowcaseRoomRefusal.MissingRoom;
    public string Prefix { get; } = prefix;
}

internal static class ShowcaseRoomSelection
{
    internal static ShowcaseRoomEntry? Resolve(IEnumerable<ShowcaseRoomEntry> rooms, string? prefix)
    {
        if (prefix is null) return null;
        if (string.IsNullOrWhiteSpace(prefix)) throw new ShowcaseRoomException(prefix);
        foreach (var room in rooms)
            if (((LocalizedText)room.Title).Resolve().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return room;
        throw new ShowcaseRoomException(prefix);
    }
}
