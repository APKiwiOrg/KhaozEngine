# Native third-party dependencies

The native build uses only the files recorded here and in the Jolt manifest. CMake consumes those
files directly from the checkout. Both components retain their MIT license.

| Component | Version | Upstream repository | Archive reference | Commit | Archive SHA-256 |
| --- | --- | --- | --- | --- | --- |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 | eb917c80bef7aceb9eca59d9328142351facdcdabe90b5242632b93c34b9e345 |
| jolt | 5.7.0 | https://github.com/jrouwe/JoltPhysics | cf16769bb0ede9c45d57d06068ff0689e9702f5c | cf16769bb0ede9c45d57d06068ff0689e9702f5c | [Jolt file manifest](jolt/files.sha256) |

Jolt keeps `Build/CMakeLists.txt`, the `Jolt/` source tree and `LICENSE`. The CPU-only subdirectory
build reads no samples, assets or upstream install templates.

The [rebase patch](patches/jolt-rebase.patch) translates rigid centres of mass and sleep samples and refits
the broadphase between updates. The upstream position setters restart the sleep timer even when activation
is suppressed. The pinned upstream inventory stays in the Jolt manifest. The separate
[post-patch inventory](patches/jolt-rebase.files.sha256) covers each changed file.

The [cloth patch](patches/jolt-cloth.patch) reports plane-projection distances, applies authored
damping in the edge and bend solves and refreshes bounds after validated vertex corrections. Its [post-patch inventory](patches/jolt-cloth.files.sha256)
covers the three changed source files.

The [solver trace patch](patches/jolt-solver-trace.patch) exposes the retained distance normal and
reports the ordered contacts at the velocity solver boundary. Its
[post-patch inventory](patches/jolt-solver-trace.files.sha256) covers the changed files.

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline, including reverse application of the Jolt patches against the upstream hashes. To restore a component, pass `jolt` or `doctest` instead. The refresh verifies the downloaded
archive and every selected file, applies and verifies the Jolt patches, then copies the result into the checkout.

## doctest file SHA-256

```text
0fe0b331fa1513dcce8604ff1fa925f32d1cea17d8aeb1c2471fad40d291adc5  doctest/LICENSE.txt
a58efc9446d70ddd5dd3b7724ebb8742882860f36f46da64d62993b02911fb6f  doctest/doctest/doctest.h
```

## Jolt patch and inventory SHA-256

```text
0f833980909b0ac0f8423f42ce1a1c9064a3ed42f2349df40f19953e37b06294  patches/jolt-rebase.patch
fdd71f529316e430c7c0c441994a2cdc2d2f9ffffae0947a4b974c14ad7789e1  patches/jolt-rebase.files.sha256
cc1a2421991e8879be675e3075a4bba9bc093d2838268dca2f85dd4c810023ff  patches/jolt-cloth.patch
089b4dfe602f5b576c4a334e1a4cce20cf58e5ef416d257111dc0fb1dc971271  patches/jolt-cloth.files.sha256
3f3d5c53723629459edda66a5314fd5ca52fdbbda2f1ef0ecde51c7e83c67e6d  patches/jolt-solver-trace.patch
17a51d8ccecf1c736f9a75b3fad5cf81fe57b96f61a7ff71c74eff849b7fe307  patches/jolt-solver-trace.files.sha256
```
