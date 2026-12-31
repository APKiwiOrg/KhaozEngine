# Native third-party dependencies

CMake reads vendored sources from the checkout. Each component directory contains its upstream
license and a file manifest with the archive SHA-256 and the SHA-256 of every retained file.
Vendor paths are relative to this directory. Notice manifests and excerpts under `notices/` are relative to `native/`.

| Component | Version | Upstream repository | Archive reference | Commit | License | Notice |
| --- | --- | --- | --- | --- | --- | --- |
| core-math | git20261204 | https://gitlab.inria.fr/core-math/core-math | e2e6db2d8dcbef1d586b0c7f10935822d0958d3e | e2e6db2d8dcbef1d586b0c7f10935822d0958d3e | MIT | `core-math/LICENSE` |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 | MIT | `doctest/LICENSE.txt` |
| fast_float | 9.0.0 | https://github.com/fastfloat/fast_float | refs/tags/v9.0.0 | 7b546290044a3ad1f44ca7a36f42356048cc4f57 | MIT | `fast_float/LICENSE-MIT` |
| hacl | 0.6.0 | https://github.com/cryspen/hacl-packages | refs/tags/c-v0.6.0 | 0a43e01ef74faffa24c13910e8d57e87f26aed91 | MIT and Apache-2.0 | `hacl/LICENSE, hacl/LICENSE-APACHE, notices/worlddata-hacl.txt` |
| jolt | 5.7.0 | https://github.com/jrouwe/JoltPhysics | cf16769bb0ede9c45d57d06068ff0689e9702f5c | cf16769bb0ede9c45d57d06068ff0689e9702f5c | MIT | `notices/physics-jolt.txt` |
| metal-cpp | macOS27.0.1_iOS27.0.1 | https://github.com/apple/metal-cpp | refs/tags/release/metal-cpp_macOS27.0.1_iOS27.0.1 | 8cdde68ae36a636c84cbb48ebcbc8f3b60251ea0 | Apache-2.0 | `metal-cpp/LICENSE.txt` |
| miniaudio | 0.11.26 | https://github.com/mackron/miniaudio | 877ea4a7c2601c7b0f2a44e83dfac42e6470fea6 | 877ea4a7c2601c7b0f2a44e83dfac42e6470fea6 | MIT-0 | `notices/audio-miniaudio.txt` |
| ogg | 1.3.6+git20260302 | https://github.com/xiph/ogg | 06a5e0262cdc28aa4ae6797627a783b5010440f0 | 06a5e0262cdc28aa4ae6797627a783b5010440f0 | BSD-3-Clause | `notices/audio-ogg.txt` |
| sdl3 | 3.4.20+git20261130 | https://github.com/libsdl-org/SDL | d6467bd8e02db10365ed6cfc9cc830d966d0c943 | d6467bd8e02db10365ed6cfc9cc830d966d0c943 | Zlib and bundled licenses | `sdl3/LICENSE.txt, notices/platform.json` |
| stb | stb_image 2.34, stb_truetype 1.28 | https://github.com/nothings/stb | 6b5799bae8a1fe3792691ef4b72ae26434c3e799 | 6b5799bae8a1fe3792691ef4b72ae26434c3e799 | MIT | `notices/image-stb.txt, notices/ijg.txt, notices/render-stb.txt` |
| vma | 3.5.0 | https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator | refs/tags/v3.5.0 | 0f1a757da579831283413295cc7f3b47eb521c77 | MIT | `vma/LICENSE.txt` |
| volk | 1.4.363 | https://github.com/zeux/volk | refs/tags/vulkan-sdk-1.4.363.0 | 54fc0d7a72887cbfc5b030d26897b2b40ac53fb8 | MIT | `volk/LICENSE.md` |
| vorbis | 1.3.7+git20260803 | https://github.com/xiph/vorbis | 1b75110b5a2754ba1931d82dd83cb822b266a21d | 1b75110b5a2754ba1931d82dd83cb822b266a21d | BSD-3-Clause and bundled licenses | `notices/audio-vorbis.txt` |
| vulkan-headers | 1.4.363 | https://github.com/KhronosGroup/Vulkan-Headers | refs/tags/vulkan-sdk-1.4.363.0 | 6802bb4733b63ed5efd3adb308a6c885ef180ea1 | Apache-2.0 OR MIT | `vulkan-headers/LICENSE.md, vulkan-headers/LICENSES/` |
| yyjson | 0.13.0 | https://github.com/ibireme/yyjson | refs/tags/0.13.0 | 6447536015f3d600f3d65323b10976103b337ca7 | MIT | `yyjson/LICENSE` |

The [Win32 clipboard build-tree patch](../src/platform/windows-sdl.cmake) reports an SDL error
when Unicode or ANSI text is available and the clipboard stays locked through the open attempts.
An empty clipboard still reads as empty. CMake checks both patch contexts against the SDL3 pin
and compiles the generated copy for Windows.

The miniaudio pin has an [ALSA build-tree patch](../src/audio/alsa-miniaudio.cmake). A disconnected
PCM can report a poll error without ever becoming writable again. The patched wait returns a loss
to the worker when ALSA reports the disconnected state, so the follower can reopen the device.
Underruns keep their existing recovery path. CMake validates the patch context and compiles the
copy on Linux.

The stb pin has a [build-tree patch](../src/image/stb-image.cmake) for visual decode workspace.
PNG sizes the IDAT buffer from the encoded chunk lengths and the inflate buffer from the packed
scanlines, including Adam7 filter rows. Its inflater stops once those scanlines are present, so
surplus output cannot grow the allocation. The native facade and patched decoder refuse CgBI,
whose stored channels and alpha do not match straight RGBA. PNG frees the inflated data after reconstruction. Progressive JPEG frees its
coefficient planes after the final transform so they do not overlap resampling. CMake checks each
patch context and compiles the generated header.

`stb_truetype.h` comes from the same stb pin and is compiled unchanged. The [text area](../README.md#text-area) of the
render domain uses it for letters, their advances and their kerning. It reads only font files that we ship ourselves,
never one from a player or a server, because its reader does not check the offsets in a file and gives no security
guarantee. Only `.ttf` ships. An `.otf` or a `.ttc` file is refused, because a file without known bounds does not get
into the engine.

A component pins its newest stable release, unless that release's stable line carries later memory-safety or
security fixes to retained files. It then pins the stable-line commit with those fixes, the version reads
`<release>+git<yyyymmdd>` and the archive reference is that commit. For CORE-MATH, which has no releases, the pin is the default branch commit.
Upstream documentation Markdown is not
retained, because the repository's dash and prose guards read every tracked Markdown file.

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline. Pass a component name to restore its tracked files from the pinned archive. The refresh
verifies the archive and every selected file before copying it into the checkout.

The [Jolt rebase patch](patches/jolt-rebase.patch) adds a bulk body translation and broadphase refit.
Jolt's position setter resets its sleep timer. The patch instead shifts the sleep samples with each
body and preserves the timer and activation state. Jolt caches contact points and body-pair offsets
in body-local space. The engine shifts its retained world-space contact witnesses separately.
The [Jolt solver trace patch](patches/jolt-solver-trace.patch) observes sorted contact constraints at the
velocity solver and exposes the retained normal of a distance constraint to the engine trace.
The solver trace patch follows the rebase patch. The upstream file manifest stays pinned to the archive.
Each patch has a [rebase](patches/jolt-rebase.files.sha256) or [solver trace](patches/jolt-solver-trace.files.sha256)
post-patch inventory. Offline verification reverses the patches in order from last to first, verifying each
intermediate state and the upstream hashes. Refresh applies the patches after checking the archive files.

## Redistribution notices

Each domain's manifest lives at `native/notices/<domain>.json` and maps each vendor or bundled
notice group to its notice paths. `all` applies to every RID, and a RID key adds paths for that RID or
provides its entire notice set. Use native-relative paths to standalone retained licenses and to
project-owned excerpts and attribution in `native/notices/`. Review bundled source and headers
against the actual platform compile inputs when changing a pin or its enabled sources.

The qualified build collects vendor and generated input paths from the shipping compiler
commands and their header dependencies. A vendor path requires its top-level notice.
`native/notices/required-groups.json` also maps exact files and directory prefixes to bundled
notice groups. Use `third_party/` for vendored paths and `build/` for generated paths relative to
the build directory. Directory prefixes end with a slash. Test-only dependencies contribute no notices.

The complete stage combines the selected domains' notices and labels each section with its
applicable RIDs. The pack refuses a compiled component or matched bundled group without notice
coverage and checks the assembled file before including it in the package. Consumer publish
copies that file beside the resolved native assets.

The image and SDL PNG/JPEG sources carry the IJG acknowledgement. The audio notices select
MIT-0 for miniaudio and its embedded decoders, Xiph BSD-3-Clause for libogg and libvorbis, and
retain the TU-Berlin LPC notice. The Vorbis decode library must strip the encoder-side Rothweiler
routine before shipping. Its source provenance stays with the attribution. SDL's manifest carries
its own Zlib terms and the notices for its bundled inputs. The Linux entries carry the Wayland
protocol notices. The pointer-gestures license block comes from Wayland Protocols 1.48 because
the retained XML predates the upstream attribution block.
