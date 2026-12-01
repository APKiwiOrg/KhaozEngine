# Native third-party dependencies

CMake reads vendored sources from the checkout. Each component directory contains its upstream
license and a file manifest with the archive SHA-256 and the SHA-256 of every retained file.
Manifest paths are relative to this directory.

| Component | Version | Upstream repository | Archive reference | Commit | License | Notice |
| --- | --- | --- | --- | --- | --- | --- |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 | MIT | `doctest/LICENSE.txt` |
| jolt | 5.7.0 | https://github.com/jrouwe/JoltPhysics | cf16769bb0ede9c45d57d06068ff0689e9702f5c | cf16769bb0ede9c45d57d06068ff0689e9702f5c | MIT | `jolt/LICENSE` |
| volk | 1.4.363 | https://github.com/zeux/volk | refs/tags/vulkan-sdk-1.4.363.0 | 54fc0d7a72887cbfc5b030d26897b2b40ac53fb8 | MIT | `volk/LICENSE.md` |
| vulkan-headers | 1.4.363 | https://github.com/KhronosGroup/Vulkan-Headers | refs/tags/vulkan-sdk-1.4.363.0 | 6802bb4733b63ed5efd3adb308a6c885ef180ea1 | Apache-2.0 OR MIT | `vulkan-headers/LICENSE.md, vulkan-headers/LICENSES/` |
| vma | 3.5.0 | https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator | refs/tags/v3.5.0 | 0f1a757da579831283413295cc7f3b47eb521c77 | MIT | `vma/LICENSE.txt` |

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline. Pass a component name to restore its tracked files from the pinned archive. The refresh
verifies the archive and every selected file before copying it into the checkout.

The [Jolt rebase patch](patches/jolt-rebase.patch) adds a bulk body translation and broadphase refit.
Jolt's position setter resets its sleep timer. The patch instead shifts the sleep samples with each
body and preserves the timer and activation state. Jolt caches contact points and body-pair offsets
in body-local space. The engine shifts its retained world-space contact witnesses separately.
The upstream file manifest stays pinned to the archive. The [patched file hashes](patches/jolt-rebase.files.sha256)
describe the checked-in copies. The offline check reverses the patch and verifies the upstream hashes,
and refresh applies it after checking the archive files.
