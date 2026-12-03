# Bundled temporal FXC listings

`roster.txt` lists the 20 Render3D roles and both decision witnesses. A dash in the variant column means the
default variant. Each fragment listing carries the SHA-256 of the exact bundled HLSL input in its
`.hlsl.sha256` companion. The capture logs the effective profile, flags and stored entry for both stages
from the native build's compile records. The importer records the verified fragment metadata, listing
line count and listing digest in `capture.json` so the grading tests can verify each saved pair.

The active tests grade visibility reads, coordinate chains, and conditional release barriers. FXC temporary counts
can differ after a compiler change. Historical listings and their original GLSL input pins live in
[`taa-visibility-dxbc`](../taa-visibility-dxbc/).
