using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class WorldstoreAbiTests
{
    [NativeFact]
    public void DocumentLeaseAndReleaseRoundTrip()
    {
        ulong document = CreateDocument();
        ulong lease = 0;
        try
        {
            var first = Lease(document);
            lease = first.lease;
            Assert.NotEqual(document, lease);
            Assert.Equal((int)KHAOZ_ERROR_WRONG_KIND, khaoz_worldstore_release_lease(document));
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_destroy_document(document));
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_worldstore_lease_current(document, &first));
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_release_lease(lease));
            Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_worldstore_release_lease(lease));
        }
        finally
        {
            if (lease != 0)
                khaoz_worldstore_release_lease(lease);
            khaoz_worldstore_destroy_document(document);
        }
    }

    [NativeFact]
    public void ChangesBetweenLeasesOfAnEmptyDocumentAreEmpty()
    {
        ulong document = CreateDocument();
        khaoz_worldstore_lease_info from = default;
        khaoz_worldstore_lease_info to = default;
        try
        {
            from = Lease(document);
            to = Lease(document);
            Assert.Equal(from.generation, to.generation);
            var counts = new khaoz_worldstore_change_counts { written = 1, required = 1 };
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_read_changes(from.lease, to.lease, null, 0, &counts));
            Assert.Equal(0u, counts.required);
            Assert.Equal(0u, counts.written);
        }
        finally
        {
            if (to.lease != 0)
                khaoz_worldstore_release_lease(to.lease);
            if (from.lease != 0)
                khaoz_worldstore_release_lease(from.lease);
            khaoz_worldstore_destroy_document(document);
        }
    }

    private static ulong CreateDocument()
    {
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong token = 0;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_create_document(&desc, &token));
        Assert.NotEqual(0UL, token);
        return token;
    }

    private static khaoz_worldstore_lease_info Lease(ulong document)
    {
        khaoz_worldstore_lease_info info;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(document, &info));
        Assert.NotEqual(0UL, info.lease);
        return info;
    }
}
