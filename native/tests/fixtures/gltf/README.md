# Comparison lists of the glTF reader

`built.txt` and `repository-models.txt` hold what SharpGLTF.Core 1.0.6, the version the engine pins, reads from the
six original fixtures and from every `.glb` of the repository outside `native/`, respectively. The six fixtures in
`models/` are `cubic.glb`, `external-image.glb`, `indices-u32.glb`, `normalised.glb`, `numbers.glb` and `sparse.glb`.
`test_render_gltf_parity.cpp` reads the same models with the native reader and compares line by line.

For each model a list holds the size of every table, one line for each accessor with a hash of its elements (packed,
sparse entries applied), and the float bits of node transforms, weights and material factors. The lists are written by
a console program outside the repository that loads each model with `ModelRoot.Load` and reads those values. They are
not written by the reader, so do not regenerate them from its output.

The models in `models/` cover what no model of the repository has: sparse accessors, 32 bit indices, normalised 8 and
16 bit rotations, cubic clips, an image beside the model and numbers that round differently when they are read
through `double`.

The rigid geometry lists come from the managed `GltfLoader` in a Release .NET 10 console tool. Build the
tool with `-p:KhaozShaderManifest=` because the loader does not use the bundled shaders. Run it from the
repository root as `dotnet KhaozEngine.Render.Tests.dll "$PWD" FORM OUTPUT`, using one of these forms.

| Form and file stem | Hosted Linux processor and runtime setting |
| --- | --- |
| `arm-fused` | ARM64 with AdvSIMD. Vector multiply-add is fused and the inverse uses cofactors. |
| `sse-fused` | x64 with SSE and FMA enabled. Vector multiply-add is fused and the inverse uses SSE. |
| `sse-plain` | x64 with `DOTNET_EnableAVX=0`. Vector multiplication and addition round separately and the inverse uses SSE. |

The tool writes the twelve built and 24 repository models in each list. It records the vertex count, index
count and two FNV-1a hashes over their packed bytes for the scene, each group and each material part. For
named nodes it records the count and one hash over length-prefixed UTF-8 names and world matrices. Native
tests read all three committed lists on each platform, with distinct required cases for built and repository models.
The repository case compares all listed assets when any is present and reports a skip when none is available.
The `geometry-*.glb` models add placement and mirrors, triangle strips and fans, colour encodings, quantized
positions, an unused collapsed node and VEC3 tangents with dense and sparse data.

The `skin-*.txt` files record the managed skinned import, attachment skeletons, animation channels and coverage
source arrays for the `skin-models/` fixtures and the repository's Player.glb. Each list uses one System.Numerics
arithmetic form. The native tests compare all three forms on every platform. Each model records one row for every
entry point, including refusals. Hashes use FNV-1a over the field bytes in managed order. The coverage comparison
rebuilds the collector's original arrays from the native occurrence, primitive, material and influence records.

`materials.txt` records what `GltfLoader` picks for each rigid and skinned material part and for the single form, for
the models in `models/`, `skin-models/` and `material-models/` and for the repository's models. One list serves every
platform, since no number in it depends on the arithmetic form. A row gives the material index, each map as the length
and FNV-1a hash of its encoded bytes, with the path under the list's root in front for an external file, the cutoff
and the emissive factor as float bits. The rows come from the loader's own `ChannelImage`, `ReadEmissiveFactor`,
`ReadAlphaCutoff` and `FirstTexturedMaterial`, before anything is decoded. A model that strict loading refuses has a
line that starts with `#` and is read again without validation, so that the loader's rule for each image is still on
record.

The comparison lists are frozen. An optional DDS, WebP or Basis Universal image the engine cannot decode yields to
a usable core image. All extension images in the recorded models start with a PNG signature, so their recorded
material rows still apply. `render.Cpu.GltfAbi` covers the fallback and its required-extension and unavailable-core
cases separately.

The models in `material-models/` cover what no model of the repository has: each texture override in its order, an
emissive map beside a factor of zero, a material without `pbrMetallicRoughness`, an unused material with a map before
a used one, images from a view, a data URI, a file and both at once, an escaped path and one through `..`, BLEND and
MASK with a cutoff of 0 and images that are empty, short, unknown or of each type with a good and a bad header.

`refused.txt` holds damaged copies of the models above, one row each: the reason of the native reader, a label where a
reason has several rows, the loader entry, the model, what `GltfLoader` answers for bytes and for a path, and the
edits. An edit exchanges a part of the JSON that stands there once (`json`), overwrites bytes of the binary chunk
(`bin`) or of the whole file (`file`), shortens it (`cut`) or appends to it (`grow`). `~N..M*text~` in an edit stands
for the text once for each number from N up to but excluding M, with `^` as the number and `&` as the next one.
An answer gives the exception type with its reason and identifiers. A `|` between two current answers allows either
exact answer. `HostPathIoFailure` permits an `IOException` or `UnauthorizedAccessException` from the current path loader.
The answer after `=>` pins the exact outcome for the loader on the native reader. Both tests make their edits from
intact models. `render.Cpu.GltfRefusalFiles` checks the native path reason and `GltfLoaderRefusalTests` checks the
managed exception. On a path, the bad-magic row enters the text reader and returns `json_invalid`. On a byte load
the native reason is still `glb_bad_magic`.
Limits that take a very large file have no row, nor has a rule that no file can break. `IncompatibleSkin` needs a
coverage map and is pinned by `CoverageImportTests`.
