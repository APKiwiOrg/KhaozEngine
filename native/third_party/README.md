# Native third-party dependencies

The native build uses only the files recorded here and in the Jolt manifest. CMake consumes those
files directly from the checkout. Both components retain their MIT license and upstream bytes.

| Component | Version | Upstream repository | Archive reference | Commit | Archive SHA-256 |
| --- | --- | --- | --- | --- | --- |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 | eb917c80bef7aceb9eca59d9328142351facdcdabe90b5242632b93c34b9e345 |
| jolt | 5.7.0 | https://github.com/jrouwe/JoltPhysics | cf16769bb0ede9c45d57d06068ff0689e9702f5c | cf16769bb0ede9c45d57d06068ff0689e9702f5c | [Jolt file manifest](jolt/files.sha256) |

Jolt keeps `Build/CMakeLists.txt`, the `Jolt/` source tree and `LICENSE`. The CPU-only subdirectory
build reads no samples, assets or upstream install templates.

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline. To restore a component, pass `jolt` or `doctest` instead. The refresh verifies the downloaded
archive and every selected file before copying it into the checkout.

## doctest file SHA-256

```text
0fe0b331fa1513dcce8604ff1fa925f32d1cea17d8aeb1c2471fad40d291adc5  doctest/LICENSE.txt
a58efc9446d70ddd5dd3b7724ebb8742882860f36f46da64d62993b02911fb6f  doctest/doctest/doctest.h
```
