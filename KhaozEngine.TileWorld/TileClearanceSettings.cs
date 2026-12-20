using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace KhaozEngine.TileWorld;

/// <summary>One authoring rule: objects tagged with any <paramref name="SubjectTags"/> keep their meshes clear of
/// objects tagged with any <paramref name="ObstacleTags"/>, allowing <paramref name="Tolerance"/> world units of
/// overlap. Validated by <see cref="TileClearanceSettings"/>, which also takes its own copy of both tag lists.
/// <para>Equality is by value: the name and every tag ordinally, tag order included, and the tolerance. The
/// synthesized record equality would compare the lists by reference, and the settings' copies would then never
/// equal the rule a caller built or a loaded world produced.</para></summary>
public sealed record TileClearanceRule(string Name, IReadOnlyList<string> SubjectTags,
    IReadOnlyList<string> ObstacleTags, float Tolerance = 0f)
{
    public bool Equals(TileClearanceRule? other) =>
        other is not null
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && SameTags(SubjectTags, other.SubjectTags)
        && SameTags(ObstacleTags, other.ObstacleTags)
        && Tolerance.Equals(other.Tolerance);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        AddTags(ref hash, SubjectTags);
        AddTags(ref hash, ObstacleTags);
        hash.Add(Tolerance);
        return hash.ToHashCode();
    }

    // Null lists only exist on a rule the settings have not validated yet, and compare equal only to null.
    static bool SameTags(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.SequenceEqual(b, StringComparer.Ordinal));

    static void AddTags(ref HashCode hash, IReadOnlyList<string>? tags)
    {
        hash.Add(tags?.Count ?? -1);
        if (tags is null) return;
        foreach (string tag in tags) hash.Add(tag, StringComparer.Ordinal);
    }
}

/// <summary>
/// A world's clearance declaration: where the object meshes live, how finely they are sampled, which tag waives
/// an object from every rule, and the rules themselves. Authoring metadata only, so it is absent from
/// <see cref="TileWorldHash.OfWorld"/> and editing it never changes a world's identity.
/// <para>Immutable. The <c>With</c> methods return a new validated instance.</para>
/// </summary>
public sealed class TileClearanceSettings
{
    public const float DefaultCellSize = 0.1f, MinCellSize = 0.02f, MaxCellSize = 1f;

    internal static TileClearanceSettings FromRows(TileWorldClearanceDto row) => new(row);

    TileClearanceSettings(TileWorldClearanceDto row)
    {
        MeshRoot = row.MeshRoot;
        CellSize = row.CellSize!.Value;
        WaiverTag = row.WaiverTag;
        Rules = Array.AsReadOnly(row.Rules.Select(r => new TileClearanceRule(r.Name,
            Array.AsReadOnly(r.SubjectTags.ToArray()), Array.AsReadOnly(r.ObstacleTags.ToArray()), r.Tolerance!.Value)).ToArray());
    }

    /// <param name="meshRoot">Directory of the object meshes, relative to the directory holding
    /// <c>world.json</c>, with forward slashes only. Never rooted, because world files are committed and shared
    /// across machines. The rule is the same on every OS: a leading slash or backslash, a drive prefix (an ASCII
    /// letter then a colon) and any backslash are refused. May be empty only while there are no rules.</param>
    /// <param name="cellSize">Sampling cell edge in world units, from <see cref="MinCellSize"/> through
    /// <see cref="MaxCellSize"/>.</param>
    /// <param name="waiverTag">Object tag that exempts an object from every rule, or null for none.</param>
    /// <param name="rules">Rules in authoring order, names unique by ordinal comparison.</param>
    /// <exception cref="ArgumentNullException"><paramref name="meshRoot"/> is null.</exception>
    /// <exception cref="TileClearanceArgumentException">Any other value outside the contract above, an empty tag
    /// list or tag, or a negative or non-finite tolerance.</exception>
    public TileClearanceSettings(string meshRoot, float cellSize = DefaultCellSize, string? waiverTag = null,
        IReadOnlyList<TileClearanceRule>? rules = null)
    {
        ArgumentNullException.ThrowIfNull(meshRoot);
        if (IsRooted(meshRoot))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceMeshRootRooted,
                $"Invalid clearance settings: meshRoot '{meshRoot}' is rooted, it must be relative to the world directory.", null)
            { MeshRoot = meshRoot };
        if (meshRoot.Contains('\\', StringComparison.Ordinal))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceMeshRootBackslash,
                $"Invalid clearance settings: meshRoot '{meshRoot}' contains a backslash, it must use forward slashes.", null)
            { MeshRoot = meshRoot };
        if (!(cellSize >= MinCellSize && cellSize <= MaxCellSize))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceCellSizeOutsideRange,
                $"Invalid clearance settings: cellSize {cellSize} is outside {MinCellSize} through {MaxCellSize}.", null)
            { CellSize = cellSize, Minimum = MinCellSize, Maximum = MaxCellSize };
        if (waiverTag is not null && string.IsNullOrWhiteSpace(waiverTag))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceWaiverTagBlank,
                "Invalid clearance settings: waiverTag cannot be empty, leave it out for no waiver.", null)
            { WaiverTag = waiverTag };

        var copied = new List<TileClearanceRule>(rules?.Count ?? 0);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (TileClearanceRule? rule in rules ?? Array.Empty<TileClearanceRule>())
        {
            TileClearanceRule checkedRule = Validated(rule, copied.Count);
            if (!names.Add(checkedRule.Name))
                throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRuleDuplicate,
                    $"Invalid clearance settings: rule '{checkedRule.Name}' is listed twice.", null)
                { RuleName = checkedRule.Name };
            copied.Add(checkedRule);
        }
        if (copied.Count > 0 && string.IsNullOrWhiteSpace(meshRoot))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceMeshRootRequired,
                "Invalid clearance settings: meshRoot is required while rules exist.", null)
            { MeshRoot = meshRoot, RuleCount = copied.Count };

        MeshRoot = meshRoot;
        CellSize = cellSize;
        WaiverTag = waiverTag;
        Rules = copied.AsReadOnly();
    }

    /// <summary>Directory of the object meshes, relative to the world directory.</summary>
    public string MeshRoot { get; }
    /// <summary>Sampling cell edge in world units.</summary>
    public float CellSize { get; }
    /// <summary>Object tag that exempts an object from every rule, or null.</summary>
    public string? WaiverTag { get; }
    /// <summary>Rules in authoring order.</summary>
    public IReadOnlyList<TileClearanceRule> Rules { get; }

    /// <summary>The rule with this ordinal name, or null.</summary>
    public TileClearanceRule? Rule(string name)
    {
        if (name is null) return null;
        foreach (TileClearanceRule rule in Rules)
            if (string.Equals(rule.Name, name, StringComparison.Ordinal)) return rule;
        return null;
    }

    /// <summary>Replaces the rule of the same name in place, or appends it.</summary>
    public TileClearanceSettings WithRule(TileClearanceRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var next = new List<TileClearanceRule>(Rules);
        int at = next.FindIndex(r => string.Equals(r.Name, rule.Name, StringComparison.Ordinal));
        if (at >= 0) next[at] = rule;
        else next.Add(rule);
        return new TileClearanceSettings(MeshRoot, CellSize, WaiverTag, next);
    }

    /// <summary>Removes the named rule.</summary>
    /// <exception cref="TileClearanceArgumentException">No rule has that name.</exception>
    public TileClearanceSettings WithoutRule(string name)
    {
        if (Rule(name) is null)
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRuleMissing,
                $"Invalid clearance settings: no rule is named '{name}'.", null)
            { RuleName = name };
        return new TileClearanceSettings(MeshRoot, CellSize, WaiverTag,
            Rules.Where(r => !string.Equals(r.Name, name, StringComparison.Ordinal)).ToList());
    }

    /// <summary>New mesh root, cell size and waiver tag, keeping the rules.</summary>
    public TileClearanceSettings With(string meshRoot, float cellSize, string? waiverTag) =>
        new(meshRoot, cellSize, waiverTag, Rules);

    // A copy with private tag lists, so a caller that keeps and edits the lists it passed in changes nothing here.
    static TileClearanceRule Validated(TileClearanceRule? rule, int ruleIndex)
    {
        if (rule is null)
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRuleNull,
                "Invalid clearance settings: a rule entry cannot be null.", null)
            { RuleIndex = ruleIndex };
        if (string.IsNullOrWhiteSpace(rule.Name))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRuleNameBlank,
                "Invalid clearance settings: a rule name cannot be empty.", null)
            { RuleName = rule.Name };
        if (!(rule.Tolerance >= 0f) || float.IsInfinity(rule.Tolerance))
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceToleranceInvalid,
                $"Invalid clearance settings: rule '{rule.Name}' tolerance {rule.Tolerance} must be finite and not negative.", null)
            { RuleName = rule.Name, Tolerance = rule.Tolerance };
        return rule with
        {
            SubjectTags = Tags(rule.SubjectTags, rule.Name, "subjectTags"),
            ObstacleTags = Tags(rule.ObstacleTags, rule.Name, "obstacleTags"),
        };
    }

    static ReadOnlyCollection<string> Tags(IReadOnlyList<string>? tags, string rule, string field)
    {
        if (tags is null || tags.Count == 0)
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceTagsEmpty,
                $"Invalid clearance settings: rule '{rule}' {field} cannot be empty.", null)
            { RuleName = rule, Field = field, TagCount = tags?.Count };
        string[] copy = tags.ToArray();
        for (int i = 0; i < copy.Length; i++)
            if (string.IsNullOrWhiteSpace(copy[i]))
                throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceTagBlank,
                    $"Invalid clearance settings: rule '{rule}' {field} cannot hold an empty tag.", null)
                { RuleName = rule, Field = field, TagIndex = i, Tag = copy[i] };
        return Array.AsReadOnly(copy);
    }

    // Decided by the characters alone rather than Path.IsPathRooted, which reads drive letters and backslashes only
    // on Windows, so a root that saves on one OS always loads on every other.
    static bool IsRooted(string meshRoot) =>
        meshRoot.StartsWith('/') || meshRoot.StartsWith('\\')
        || (meshRoot.Length >= 2 && meshRoot[1] == ':' && char.IsAsciiLetter(meshRoot[0]));
}
