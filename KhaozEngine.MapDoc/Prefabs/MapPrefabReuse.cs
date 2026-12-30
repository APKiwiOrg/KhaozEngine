using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KhaozEngine.MapDoc.Identity;

namespace KhaozEngine.MapDoc.Prefabs;

internal sealed class MapPrefabReuse
{
    static readonly ConditionalWeakTable<MapPrefabAsset, Dictionary<MapPrefabChildKey, ChildFact>> Definitions = new();
    readonly Dictionary<MapPrefabChildKey, ChildFact> _facts;
    readonly HashSet<MapPrefabChildKey> _changed = new();
    internal int DigestsWritten { get; private set; }
    internal int FormsWritten { get; private set; }
    internal int VerdictsChecked { get; private set; }

    internal void CountVerdict() => VerdictsChecked++;

    MapPrefabReuse(MapPrefabAsset asset, IReadOnlyList<MapPrefabOverride> overrides)
    {
        _facts = Definitions.GetValue(asset, static asset =>
        {
            // Definition facts belong to the verified closure rather than the current scene.
            using var definition = Scene.MapSceneAdmission.Suspend();
            var facts = new Dictionary<MapPrefabChildKey, ChildFact>(asset.Children.Count);
            foreach (var child in asset.Children) facts.Add(child.Key, Capture(child));
            foreach (var row in asset.MaterializedAttachments)
                foreach (var child in row.Children)
                {
                    MapPrefabChildKey key = new(child.Child.Kind, child.Child.Id);
                    var fact = facts[key];
                    if (fact.IdentityPose) facts[key] = fact with
                    {
                        FrameDigest = MapPrefabJson.Digest("kemap/effective-frame/1",
                            new { SourceDigest = fact.Digest, row.PlacementFrame, child.OwnerLocalPose }),
                    };
                }
            return facts;
        });
        foreach (var change in overrides)
            if (change is not MapPrefabRemoveOverride { Previous: null }) _changed.Add(change.Child);
        foreach (var attachment in asset.MaterializedAttachments)
            foreach (var child in attachment.Children)
            {
                var key = new MapPrefabChildKey(child.Child.Kind, child.Child.Id);
                if (_facts.TryGetValue(key, out var fact) && !fact.IdentityPose) _changed.Add(key);
            }
    }

    internal static MapPrefabReuse ForVerifiedAsset(MapPrefabAsset asset, IReadOnlyList<MapPrefabOverride> overrides) =>
        new(asset, overrides);

    internal bool Knows(MapPrefabChildKey key) => Find(key) is not null;

    internal string? CapturedDigest(MapPrefabChildKey key, string owner) =>
        Knows(new(MapPrefabChildKind.Placement, owner)) ? Find(key)?.FrameDigest : null;

    internal string Digest(MapPrefabChild child)
    {
        if (Find(child.Key) is { } fact) return fact.Digest;
        DigestsWritten++;
        return MapPrefabIdentity.ChildDigest(child);
    }

    internal static void RequireForm(MapPrefabAsset asset, MapPrefabReuse? reuse)
    {
        if (reuse is not null && reuse.Fits(asset)) return;
        using JsonDocument json = JsonDocument.Parse(MapPrefabJson.Bytes(asset));
        MapPrefabJson.Preflight(json.RootElement);
    }

    bool Fits(MapPrefabAsset asset)
    {
        try
        {
            byte[] envelope = MapPrefabJson.Bytes(asset with { Children = [] });
            using JsonDocument json = JsonDocument.Parse(envelope);
            var usage = MapPrefabCollectionPreflight.Read(json.RootElement, MapPrefabJson.Limits).AddChildren(asset.Children.Count);
            long bytes = envelope.LongLength + Math.Max(0, asset.Children.Count - 1);
            foreach (var child in asset.Children)
            {
                var fact = Find(child.Key);
                if (fact is null)
                {
                    FormsWritten++;
                    fact = Capture(child);
                }
                bytes += fact.Bytes;
                if (bytes > MapPrefabJson.Limits.MaxPayloadBytes) return false;
                usage = usage.Add(fact.Collections);
            }
            return bytes <= MapPrefabJson.Limits.MaxPayloadBytes && usage.Fits(MapPrefabJson.Limits);
        }
        catch (Exception error) when (error is MapDocumentException or JsonException or InvalidOperationException or
            ArgumentException or FormatException or OverflowException)
        {
            // Recheck the full form to preserve the first refusal and its indexed path.
            return false;
        }
    }

    ChildFact? Find(MapPrefabChildKey key) => _changed.Contains(key) ? null : _facts.GetValueOrDefault(key);

    static ChildFact Capture(MapPrefabChild child)
    {
        byte[] bytes = MapPrefabJson.Bytes(child);
        using var hash = new MapCanonical.HashingBufferWriter();
        hash.Append("kemap/prefab-child/1\0"u8);
        hash.Append(bytes);
        using JsonDocument json = JsonDocument.Parse(bytes);
        var usage = MapPrefabCollectionPreflight.Read(json.RootElement, MapPrefabJson.Limits);
        var pose = child.LocalTransform;
        bool identity = BitConverter.SingleToInt32Bits(pose.Position.X) == 0 &&
            BitConverter.SingleToInt32Bits(pose.Position.Y) == 0 && BitConverter.SingleToInt32Bits(pose.Position.Z) == 0 &&
            BitConverter.SingleToInt32Bits(pose.YawRadians) == 0 && pose.Scale == 1;
        return new(Convert.ToHexStringLower(hash.GetHashAndReset()), bytes.LongLength, usage, identity);
    }

    sealed record ChildFact(string Digest, long Bytes, MapPrefabCollectionUsage Collections, bool IdentityPose,
        string? FrameDigest = null);
}
