using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>The hash of a draft's opening and work, in one form that no two different drafts share.</summary>
internal static class ContentDraftHash
{
    const int Missing = -1;

    internal static string Of(ContentDraft draft)
    {
        var bytes = new ArrayBufferWriter<byte>();
        Add(bytes, draft.BaseVersion);
        Add(bytes, draft.OpenedAtUtc.UtcTicks);
        Add(bytes, draft.OpenedBy);
        Add(bytes, draft.Note);

        Add(bytes, draft.Changes.Edits.Count);
        foreach (ContentEdit edit in draft.Changes.Edits)
        {
            Add(bytes, edit);
        }

        Add(bytes, draft.TextEditCount);
        Add(bytes, draft.LanguageIntroductionCount);
        if (draft.TextState is ContentDraftTextState text)
        {
            foreach (ContentTextEdit edit in text.Edits)
            {
                Add(bytes, edit.Target.Type.Value);
                Add(bytes, edit.Target.Key);
                Add(bytes, edit.Target.FieldName);
                Add(bytes, edit.Target.Language);
                Add(bytes, (long)edit.Operation);
                Add(bytes, edit.Value);
            }

            foreach (ContentTextLanguageDeclaration language in text.Introductions)
            {
                Add(bytes, language.Language);
                Add(bytes, language.WireTag);
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes.WrittenSpan));
    }

    static void Add(ArrayBufferWriter<byte> bytes, ContentEdit edit)
    {
        Add(bytes, edit.Type.Value);
        Add(bytes, edit.DefinitionId);
        Add(bytes, edit.Key);
        Add(bytes, (long)edit.Operation);
        Add(bytes, (long)edit.RetirePolicy);
        Add(bytes, edit.ReplacementId);
        Add(bytes, edit.ForkKey);
        Add(bytes, edit.ForkFlagField);
        Add(bytes, edit.FamilyId is null ? 0 : 1);
        Add(bytes, edit.FamilyId ?? 0);
        Add(bytes, edit.ImportedAsRetired ? 1 : 0);
        Add(bytes, edit.Fields.Count);
        foreach (ContentFieldEdit field in edit.Fields)
        {
            Add(bytes, field.Name);
            Add(bytes, (long)field.Value.Kind);
            Add(bytes, field.Value.IsAbsent ? 1 : 0);
            Add(bytes, field.Value.Number);
            Add(bytes, field.Value.Bytes.Span);
        }
    }

    static void Add(ArrayBufferWriter<byte> bytes, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(bytes.GetSpan(sizeof(long)), value);
        bytes.Advance(sizeof(long));
    }

    static void Add(ArrayBufferWriter<byte> bytes, ReadOnlySpan<byte> value)
    {
        Add(bytes, value.Length);
        bytes.Write(value);
    }

    static void Add(ArrayBufferWriter<byte> bytes, ContentKey key)
        => Add(bytes, key.IsEmpty ? null : key.ToString());

    static void Add(ArrayBufferWriter<byte> bytes, string? value)
    {
        if (value is null)
        {
            Add(bytes, Missing);
            return;
        }

        // The code units as they are: an encoder writes the same replacement for every unpaired surrogate.
        Add(bytes, MemoryMarshal.AsBytes(value.AsSpan()));
    }
}
