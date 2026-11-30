# Native third-party dependencies

CMake reads vendored sources from the checkout. Each component directory contains its upstream
license and a file manifest with the archive SHA-256 and the SHA-256 of every retained file.
Manifest paths are relative to this directory.

| Component | Version | Upstream repository | Archive reference | Commit |
| --- | --- | --- | --- | --- |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 |
| miniaudio | 0.11.26 | https://github.com/mackron/miniaudio | 877ea4a7c2601c7b0f2a44e83dfac42e6470fea6 | 877ea4a7c2601c7b0f2a44e83dfac42e6470fea6 |
| ogg | 1.3.6+git20260302 | https://github.com/xiph/ogg | 06a5e0262cdc28aa4ae6797627a783b5010440f0 | 06a5e0262cdc28aa4ae6797627a783b5010440f0 |
| sdl3 | 3.4.20+git20261129 | https://github.com/libsdl-org/SDL | 349e419cbce8ebd3845ed50beff8b68a3a156b48 | 349e419cbce8ebd3845ed50beff8b68a3a156b48 |
| stb | 2.34 | https://github.com/nothings/stb | 6b5799bae8a1fe3792691ef4b72ae26434c3e799 | 6b5799bae8a1fe3792691ef4b72ae26434c3e799 |
| vorbis | 1.3.7+git20260803 | https://github.com/xiph/vorbis | 1b75110b5a2754ba1931d82dd83cb822b266a21d | 1b75110b5a2754ba1931d82dd83cb822b266a21d |

The SDL3 pin has a [Cocoa build-tree patch](../src/platform/cocoa-sdl.cmake). When Cocoa finishes
moving a window or handling a focus click, a pending cursor warp clears SDL's previous pointer
position before issuing the warp. Intervening motion can otherwise make SDL publish the cursor
restore as relative player input. CMake compiles the patched copy only on macOS and checks the
patch context against the pinned source. Hosted macOS CI opts into the real cursor regression
with `KE_NATIVE_COCOA_WARP_TESTS=1`.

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

A component pins its newest stable release, unless that release's stable line carries later memory-safety or
security fixes to retained files. It then pins the stable-line commit with those fixes, the version reads
`<release>+git<yyyymmdd>` and the archive reference is that commit. Upstream documentation Markdown is not
retained, because the repository's dash and prose guards read every tracked Markdown file.

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline. Pass a component name to restore its tracked files from the pinned archive. The refresh
verifies the archive and every selected file before copying it into the checkout.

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
