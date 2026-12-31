using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Authoring;

/// <summary>What a draft's hash tells apart, and what it does not.</summary>
public sealed class ContentDraftHashTests
{
    static readonly DateTimeOffset Opened = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    static readonly ContentTypeId Type = new(1024);
    static readonly ContentKey Key = new("sword");

    /// <summary>No two of these drafts share a hash, one character moved between neighbouring parts and a missing text beside an empty one included.</summary>
    [Fact]
    public void EveryPartOfADraftChangesItsHash()
    {
        ContentFieldValue one = Number(ContentFieldKind.Int, 1);
        (string Name, ContentDraft Draft)[] drafts =
        [
            ("nothing", Draft()),
            ("base version", Draft(baseVersion: 2)),
            ("opening time by one tick", Draft(openedAt: Opened.AddTicks(1))),
            ("opener", Draft(openedBy: "c")),
            ("note", Draft(note: "c")),
            ("two characters beside one", Draft(openedBy: "ab", note: "c")),
            ("one character from the opener to the note", Draft(openedBy: "a", note: "bc")),
            ("an unpaired surrogate", Draft(note: "\ud800")),
            ("another unpaired surrogate", Draft(note: "\ud801")),
            ("row", Draft(rows: [Add(1)])),
            ("two rows", Draft(rows: [Add(1), ContentEdit.Add(Type, new ContentKey("bow"), Fields(one))])),
            ("two rows in another order", Draft(rows: [ContentEdit.Add(Type, new ContentKey("bow"), Fields(one)), Add(1)])),
            ("type", Draft(rows: [ContentEdit.Add(new ContentTypeId(1025), Key, Fields(one))])),
            ("key", Draft(rows: [ContentEdit.Add(Type, new ContentKey("swore"), Fields(one))])),
            ("value", Draft(rows: [Add(2)])),
            ("value kind", Draft(rows: [ContentEdit.Add(Type, Key, Fields(Number(ContentFieldKind.ScaledInt, 1)))])),
            ("absent value", Draft(rows: [ContentEdit.Add(Type, Key, Fields(ContentFieldValue.Absent(ContentFieldKind.Int)))])),
            ("zero value", Draft(rows: [Add(0)])),
            ("bytes", Draft(rows: [ContentEdit.Add(Type, Key, Fields(Bytes(1, 2)))])),
            ("other bytes", Draft(rows: [ContentEdit.Add(Type, Key, Fields(Bytes(1, 3)))])),
            ("field name", Draft(rows: [ContentEdit.Add(Type, Key, [new ContentFieldEdit("valuf", one)])])),
            ("a second field", Draft(rows: [ContentEdit.Add(Type, Key, [new ContentFieldEdit("value", one), new ContentFieldEdit("other", one)])])),
            ("family zero beside none", Draft(rows: [ContentEdit.Add(Type, Key, Fields(one), 0)])),
            ("family", Draft(rows: [ContentEdit.Add(Type, Key, Fields(one), 1)])),
            ("another family", Draft(rows: [ContentEdit.Add(Type, Key, Fields(one), 2)])),
            ("import", Draft(rows: [ContentEdit.Import(Type, 7, Key, Fields(one), null, false)])),
            ("import of another id", Draft(rows: [ContentEdit.Import(Type, 8, Key, Fields(one), null, false)])),
            ("import of a retired row", Draft(rows: [ContentEdit.Import(Type, 7, Key, Fields(one), null, true)])),
            ("update", Draft(rows: [ContentEdit.Update(Type, 7, Key, Fields(one))])),
            ("retire", Draft(rows: [ContentEdit.Retire(Type, 7, Key, ContentRetirePolicy.Placeholder, 0)])),
            ("retire by another policy", Draft(rows: [ContentEdit.Retire(Type, 7, Key, ContentRetirePolicy.Replacement, 0)])),
            ("retire to a row", Draft(rows: [ContentEdit.Retire(Type, 7, Key, ContentRetirePolicy.Replacement, 8)])),
            ("retire to another row", Draft(rows: [ContentEdit.Retire(Type, 7, Key, ContentRetirePolicy.Replacement, 9)])),
            ("fork", Draft(rows: [ContentEdit.Fork(Type, 7, Key, new ContentKey("old"), "legacy", [])])),
            ("fork under another key", Draft(rows: [ContentEdit.Fork(Type, 7, Key, new ContentKey("ole"), "legacy", [])])),
            ("fork with another flag", Draft(rows: [ContentEdit.Fork(Type, 7, Key, new ContentKey("old"), "legacz", [])])),
            ("one character from the fork's key to its flag", Draft(rows: [ContentEdit.Fork(Type, 7, Key, new ContentKey("ol"), "dlegacy", [])])),
            ("text", Draft(text: [ContentTextEdit.Set(Target("name", "en"), "Sword")])),
            ("text value", Draft(text: [ContentTextEdit.Set(Target("name", "en"), "Swore")])),
            ("empty text", Draft(text: [ContentTextEdit.Set(Target("name", "en"), string.Empty)])),
            ("removed text", Draft(text: [ContentTextEdit.Remove(Target("name", "en"))])),
            ("text field", Draft(text: [ContentTextEdit.Set(Target("title", "en"), "Sword")])),
            ("text language", Draft(text: [ContentTextEdit.Set(Target("name", "fr"), "Sword")])),
            ("text of another row", Draft(text: [ContentTextEdit.Set(new ContentTextTarget(Type, new ContentKey("bow"), "name", "en"), "Sword")])),
            ("text of another type", Draft(text: [ContentTextEdit.Set(new ContentTextTarget(new ContentTypeId(1025), Key, "name", "en"), "Sword")])),
            ("introduced language", Draft(languages: [ContentTextLanguageDeclaration.Introduce("en-us")])),
            ("introduced language in another spelling", Draft(languages: [new ContentTextLanguageDeclaration("en-us", "en-US")])),
        ];

        Dictionary<string, string[]> shared = drafts
            .GroupBy(static draft => draft.Draft.Hash, static draft => draft.Name)
            .Where(static group => group.Count() > 1)
            .ToDictionary(static group => group.Key, static group => group.ToArray());

        Assert.True(shared.Count == 0, string.Join(" | ", shared.Values.Select(static names => string.Join(" = ", names))));
    }

    /// <summary>A freeze, a read that cannot show text and another time zone's spelling of the opening leave a draft the same.</summary>
    [Fact]
    public void WhatIsNotTheDraftsWorkDoesNotChangeItsHash()
    {
        string hash = Draft(rows: [Add(1)]).Hash;

        Assert.Equal(hash, Draft(rows: [Add(1)], frozenFor: 1).Hash);
        Assert.Equal(hash, Draft(rows: [Add(1)], openedAt: Opened.ToOffset(TimeSpan.FromHours(13))).Hash);
        Assert.Equal(hash, new ContentDraft(1, "a", Opened, "b", new ContentChangeSet([Add(1)])).Hash);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    static ContentDraft Draft(
        int baseVersion = 1,
        DateTimeOffset? openedAt = null,
        string openedBy = "a",
        string note = "b",
        ContentEdit[]? rows = null,
        ContentTextEdit[]? text = null,
        ContentTextLanguageDeclaration[]? languages = null,
        int? frozenFor = null)
        => new(
            new ContentDraftTextState(text ?? [], languages ?? []),
            baseVersion,
            openedBy,
            openedAt ?? Opened,
            note,
            new ContentChangeSet(rows ?? []),
            frozenFor);

    static ContentEdit Add(int value) => ContentEdit.Add(Type, Key, Fields(Number(ContentFieldKind.Int, value)));

    static ContentFieldEdit[] Fields(ContentFieldValue value) => [new ContentFieldEdit("value", value)];

    static ContentFieldValue Number(ContentFieldKind kind, long value) => ContentFieldValue.OfNumber(kind, value);

    static ContentFieldValue Bytes(params byte[] value) => ContentFieldValue.OfBytes(ContentFieldKind.OpaqueBytes, value);

    static ContentTextTarget Target(string field, string language) => new(Type, Key, field, language);
}
