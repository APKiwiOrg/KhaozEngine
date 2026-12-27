# Comparison lists of the glTF reader

`built.txt` and `repository-models.txt` hold what SharpGLTF.Core 1.0.6, the version the engine pins, reads from the
models here in `models/` and from every `.glb` of the repository outside `native/`. `test_render_gltf_parity.cpp`
reads the same models with the native reader and compares line by line.

For each model a list holds the size of every table, one line for each accessor with a hash of its elements (packed,
sparse entries applied), and the float bits of node transforms, weights and material factors. The lists are written by
a console program outside the repository that loads each model with `ModelRoot.Load` and reads those values. They are
not written by the reader, so do not regenerate them from its output.

The models in `models/` cover what no model of the repository has: sparse accessors, 32 bit indices, normalised 8 and
16 bit rotations, cubic clips, an image beside the model and numbers that round differently when they are read
through `double`.

The rigid geometry lists `arm-fused.txt`, `sse-fused.txt` and `sse-plain.txt` come from the engine's managed
`GltfLoader` on ARM64, x64 with FMA and x64 with `DOTNET_EnableAVX=0`. Each list covers the built and repository
models. It records the vertex count, index count and two FNV-1a hashes over their packed bytes for the scene,
each group and each material part. For named nodes it records the count and one hash over length-prefixed UTF-8
names and world matrices. Native tests check all three lists on each platform. The `geometry-*.glb` models add
placement and mirrors, triangle strips and fans, colour encodings, quantized positions and an unused collapsed node.
