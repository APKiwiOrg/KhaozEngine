using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_save_flags;

namespace KhaozEngine.TileWorld;

internal sealed unsafe class TileNativeVersionSave : ITileSaveBackend
{
    internal static TileNativeVersionSave Instance { get; } = new();

    public TilePreparedSave Prepare(TileSaveLock lease, TileSaveDestination destination, TileVersionHold version,
        RegionCoord[] changed, bool create)
    {
        nint commit = NativeLibrary.GetExport(NativeLibraryGate.Require(), nameof(khaoz_tiles_commit_save));
        ulong product = version.ProductLease(out _);
        var keys = Array.ConvertAll(changed, c => new khaoz_tiles_region_coord { rx = c.Rx, rz = c.Rz });
        var input = new khaoz_tiles_save_version_input
        {
            byte_size = (uint)sizeof(khaoz_tiles_save_version_input), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            lease = product, expected_lineage = version.Version.Lineage, changed_count = (uint)keys.Length,
        };
        if (create) input.flags |= (uint)KHAOZ_TILES_SAVE_CREATE;
        if (destination.AtHome) input.flags |= (uint)KHAOZ_TILES_SAVE_HOME;
        if (destination.Force) input.flags |= (uint)KHAOZ_TILES_SAVE_FORCE;
        if (destination.Replace) input.flags |= (uint)KHAOZ_TILES_SAVE_REPLACE;
        var old = destination.Baseline?.Known;
        var attempted = destination.Baseline?.Attempted;
        if (old is not null)
        {
            input.flags |= (uint)KHAOZ_TILES_SAVE_BASELINE_KNOWN;
            input.baseline = old.Revision;
        }
        if (attempted is not null)
        {
            input.flags |= (uint)KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN;
            input.uncertain = attempted.Revision;
        }
        return Borrow(old?.File, oldToken => Borrow(attempted?.File, attemptedToken =>
        {
            var request = input;
            request.baseline_world = oldToken;
            request.uncertain_world = attemptedToken;
            return lease.Borrow(token =>
            {
                var borrowed = request;
                fixed (khaoz_tiles_region_coord* key = keys)
                {
                    borrowed.changed = key;
                    return Plan(lease, destination, token, &borrowed, commit);
                }
            });
        }));
    }

    private static TilePreparedSave Borrow(TileFileHandle? file, Func<ulong, TilePreparedSave> use) =>
        file is null ? use(0) : file.Borrow(use);

    private static PlanReceipt Plan(TileSaveLock lease, TileSaveDestination destination, ulong token,
        khaoz_tiles_save_version_input* input, nint commit)
    {
        var plan = new TileFileHandle();
        var old = new TileFileHandle();
        var next = new TileFileHandle();
        try
        {
            khaoz_tiles_save_prepared prepared = default;
            khaoz_tiles_refusal refusal = default;
            int status = khaoz_tiles_plan_version_save(token, input, &prepared, &refusal);
            plan.Own(prepared.plan);
            old.Own(prepared.previous_world);
            next.Own(prepared.next_world);
            try { TileNativeRefusal.ThrowIfSaveFailed(status, refusal, lease); }
            catch (TileWorldException error) when (error.Reason == TileWorldRefusal.WorldChangedOnDisk)
            {
                throw TileSaveConflict.Describe(lease, destination, error.ExpectedHash, error.ActualHash, error.Region);
            }
            catch (TileWorldException error)
            {
                throw error.WithSaveResult(error.Message, lease.Directory, TileWorldSaveOutcome.Refused);
            }
            if (plan.IsInvalid || next.IsInvalid)
                throw new InvalidDataException("Native tiles returned an incomplete save plan.");
            var before = old.IsInvalid ? new TileSavedManifest(prepared.previous_revision, null) : Manifest(old, prepared.previous_revision);
            var after = Manifest(next, prepared.next_revision);
            var hashes = DecodeReceipt(plan.Read(KHAOZ_TILES_FILE_SAVE_RECEIPT), after.Rows!.Manifest);
            return new(lease, plan, prepared.plan, commit, before, after, hashes);
        }
        catch
        {
            plan.Dispose();
            old.Dispose();
            next.Dispose();
            throw;
        }
    }

    private static TileSavedManifest Manifest(TileFileHandle owner, khaoz_tiles_file_revision revision) =>
        new(revision, TileManifestRows.Decode(owner.Read(KHAOZ_TILES_FILE_MANIFEST_ROWS)), owner);

    private static Dictionary<RegionCoord, string> DecodeReceipt(ReadOnlySpan<byte> bytes, TileWorldManifest manifest)
    {
        const int width = 76;
        if (bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != manifest.Regions.Count ||
            bytes.Length != 4L + (long)width * manifest.Regions.Count)
            throw new InvalidDataException("Native tiles returned an invalid save receipt size.");
        var resident = new Dictionary<RegionCoord, string>();
        bytes = bytes[4..];
        foreach (var row in manifest.Regions)
        {
            var key = new RegionCoord(BinaryPrimitives.ReadInt32LittleEndian(bytes), BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]));
            string raw = Convert.ToHexStringLower(bytes.Slice(8, 32));
            uint present = BinaryPrimitives.ReadUInt32LittleEndian(bytes[40..]);
            var canonical = bytes.Slice(44, 32);
            if (key != new RegionCoord(row.Rx, row.Rz) || !StringComparer.OrdinalIgnoreCase.Equals(raw, row.Hash) ||
                present > 1 || (present == 0 && canonical.ContainsAnyExcept((byte)0)))
                throw new InvalidDataException("Native tiles returned an inconsistent region in the save receipt.");
            if (present != 0) resident.Add(key, Convert.ToHexStringLower(canonical));
            bytes = bytes[width..];
        }
        return resident;
    }

    private sealed class PlanReceipt(TileSaveLock lease, TileFileHandle plan, ulong token, nint commit,
        TileSavedManifest before, TileSavedManifest after, Dictionary<RegionCoord, string> resident) : TilePreparedSave
    {
        private int _status;
        private khaoz_tiles_refusal _refusal;

        internal override TileSavedManifest Previous => before;
        internal override TileSavedManifest Next => after;
        internal override IReadOnlyDictionary<RegionCoord, string> ResidentHashes => resident;

        internal override TileWorldSaveOutcome Commit()
        {
            khaoz_tiles_save_reply reply = default;
            _status = ((delegate* unmanaged[Cdecl]<ulong, khaoz_tiles_save_reply*, int>)commit)(token, &reply);
            _refusal = reply.refusal;
            if (_status != (int)KHAOZ_OK) return TileWorldSaveOutcome.Uncertain;
            plan.SetHandleAsInvalid();
            return (TileWorldSaveOutcome)reply.outcome;
        }

        internal override void ThrowFailure()
        {
            var refusal = _refusal;
            _refusal = default;
            TileNativeRefusal.ThrowIfSaveFailed(_status, refusal, lease);
        }

        public override void Dispose()
        {
            plan.Dispose();
            if (!RetainedPrevious) before.File?.Dispose();
            if (!RetainedNext) after.File?.Dispose();
            ulong detail = _refusal.detail;
            _refusal = default;
            if (detail != 0) khaoz_tiles_release_refusal(detail);
        }
    }
}
