# Native third-party dependencies

CMake reads vendored sources from the checkout. Each component directory contains its upstream
license and a file manifest with the archive SHA-256 and the SHA-256 of every retained file.
Manifest paths are relative to this directory.

| Component | Version | Upstream repository | Archive reference | Commit |
| --- | --- | --- | --- | --- |
| doctest | 2.5.0 | https://github.com/doctest/doctest | refs/tags/v2.5.0 | d44d4f6e66232d716af82f00a063759e9d0e50d6 |

Run `sh native/scripts/refresh-third-party.sh --check` to verify the complete inventory and hashes
offline. Pass a component name to restore its tracked files from the pinned archive. The refresh
verifies the archive and every selected file before copying it into the checkout.
