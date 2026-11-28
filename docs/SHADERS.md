# Shaders

Engine shaders are written in Slang and compiled at build time into one bundle per owning assembly. The
bundle carries SPIR-V, MSL and HLSL for every program plus its reflected bindings, and the runtime reads it
with `GpuShaderBundle.FromAssembly`. Game repos and players need no shader tool: the bundle ships inside the
engine assembly.

## Engine programs

| Assembly | Manifest | Programs | Owner |
|---|---|---|---|
| `KhaozEngine.Render2D` | `Shaders/programs.json` | `sprite`, `sprite.masked` | `SpriteBatch`, `MaskedSpriteBatchResources` |
| `KhaozEngine.Gpu` | `Shaders/programs.json` | `scaledCopy` | `GpuScaledCopy` |

Each owner reads its assembly's bundle once, through a static `Lazy<GpuShaderBundle>`, and creates its shader
set with `CreateShaders(bundle.Get(id))`. `sprite` and `sprite.masked` share the sprite vertex stage through the
`khaoz.sprite` module, so both programs carry byte-identical vertex payloads. Every other engine program is
still GLSL and goes through `CreateShadersFromSpirv`.

### Writing a program

- Every resource carries `[[vk::binding(binding, set)]]` and every user varying `[[vk::location(n)]]`, so a
  renderer's declared layouts mean the same set and binding on every backend.
- slangc reflects every global of the compiled file into the program's bindings, used or not, and the build
  step requires the vertex and fragment reflection to agree. So an entry file declares exactly the resources
  its program binds, and two programs with different resources get two entry files. Code they share lives in
  a module (`import khaoz.sprite;` reads `khaoz/sprite.slang` under the manifest folder) that declares types
  and functions but no resources, because slangc numbers an imported module's globals after the entry file's
  own, which would break the Direct3D 11 register rule.
- Declare resources in set then binding order, which keeps every register file in the order that rule needs.
- A vertex output is one flat struct of varyings. slangc 2026.23 crashes emitting Metal for a vertex output
  that nests a struct of two or more varyings
  ([shader-slang/slang#8183](https://github.com/shader-slang/slang/issues/8183)).
- Slang lowers a scalar `?:` to a branch, so a derivative (`fwidth`, `ddx`, `ddy`) that feeds one is hoisted
  out of the select into its own statement, keeping it in uniform control flow.
- Write shifts and masks with unsigned literals (`1u`). A signed literal reaches the HLSL as a 64-bit `L`
  literal.
- A vertex stage that reads its vertex index takes `SV_VertexID` and, on SPIR-V, reads the `VertexIndex`
  built-in through a `__target_switch` (see `KhaozEngine.Gpu/Shaders/scaledCopy.slang`). On SPIR-V slangc lowers
  `SV_VertexID` to `VertexIndex` minus `BaseVertex`, which declares the `DrawParameters` capability the engine's
  Vulkan device does not enable, so Vulkan validation refuses the module.

### Bundle hashes

`ShaderBundleHashTests` records, per engine assembly, the SHA-256 of the whole embedded bundle and of every
program, variant, stage and payload, in `KhaozEngine.Render.Tests/Gpu/shader-bundle-hashes/<assembly>.sha256.txt`.
It runs on every CI host, so a pass on macOS, Linux and Windows proves the bundles are byte-identical across
hosts. After a deliberate shader change, run the goldens on all three backends first, then
`scripts/update-shader-bundle-hashes.sh`, and read the diff: a moved line names the program, stage and
payload that changed.

## The build step

### Opting a project in

A project opts in with one property, a path relative to the project folder:

```xml
<KhaozShaderManifest>Shaders/programs.json</KhaozShaderManifest>
```

`Directory.Build.targets` imports [`build/KhaozEngine.Shaders.targets`](../build/KhaozEngine.Shaders.targets),
which does nothing for a project without the property. With it, the project gains:

- A build-only reference to [`tools/KhaozEngine.ShaderBuild`](../tools/KhaozEngine.ShaderBuild), so the tool
  builds first. The reference sets `ReferenceOutputAssembly="false"` and `PrivateAssets="all"`, so the owning
  assembly never references the tool and its package never lists it as a dependency.
  [DEPENDENCY-SEAMS.md](DEPENDENCY-SEAMS.md#shader-build-tool-a-build-only-edge) records the edge.
- The `KhaozBuildShaders` target, which runs `dotnet exec KhaozEngine.ShaderBuild.dll --manifest <manifest>
  --out <bundle> --pins build/slangc.pins.json` before the resource and compile steps.
- The bundle at `$(IntermediateOutputPath)khaoz.shaders.json`, embedded with the logical name
  `<AssemblyName>.khaoz.shaders.json`, which is the name `GpuShaderBundle.FromAssembly` reads.

### Incrementality

`KhaozBuildShaders` declares its inputs and its one output, so a build with nothing changed skips the tool
and embeds the existing bundle. The inputs are the manifest, every `*.slang` file under the manifest's folder
(the `KhaozShaderSource` item, which a project can extend), `build/slangc.pins.json` and the tool assembly.
A tool rebuild therefore rebuilds every bundle, and a tool change runs full Product CI. The tool writes the
bundle through a rename, so MSBuild never sees a half-written output. Design-time builds skip the target, and
`dotnet clean` removes the bundle.

### Failures

The tool exits 1 when slangc or spirv-val rejects a shader and 2 on any other refusal, and either fails the
build. slangc diagnostics use the `file(line,col): error` form, so MSBuild reports them as errors at the
shader source line.

### slangc: the pin, the override and the cache

[`build/slangc.pins.json`](../build/slangc.pins.json) pins one slangc version. For each supported host
runtime identifier (`osx-arm64`, `linux-x64`, `linux-arm64`, `win-x64`) it names the release archive URL, its
SHA-256 and the executable's path inside the archive. Every bundle records the slangc version that built it.

- `SLANGC` names a slangc executable to use instead of the download. The target passes it to the tool as
  `--slangc`. The tool refuses an executable that does not report the pinned version, so an override can
  never build a bundle that another machine could not reproduce.
- Without `SLANGC`, the tool downloads the pinned archive, verifies its digest, and extracts it into the cache.
  A first build with no network fails once with a message that names `SLANGC` and the pinned version, and
  leaves no partial cache behind.
- `KHAOZ_SLANGC_CACHE` sets the cache root. The default is `khaozengine/slangc` under the user's local
  application data folder: `%LOCALAPPDATA%` on Windows, `~/Library/Application Support` on macOS and
  `$XDG_DATA_HOME` (else `~/.local/share`) on Linux.

The cache holds one folder per version and host, `<cacheRoot>/<version>/<rid>/`. A download extracts into a
`.staging-*` folder under the root and is published under `<cacheRoot>/.publish.lock`, an exclusive file lock
that also serialises repairing a damaged folder. Concurrent builds into an empty cache may each download, but
the first to take the lock publishes and the others reuse its folder, and no build reads a half-extracted
folder. A build waits up to two minutes for the lock, then fails with a message naming `SLANGC`.

A shared cache root needs working file locking. The publish lock does nothing when
`DOTNET_SYSTEM_IO_DISABLEFILELOCKING` is set, or on a filesystem without working `flock`, such as some NFS
setups. Give each machine its own cache root in those cases.

### SPIR-V validation

The tool runs `spirv-val --target-env vulkan1.3` on every SPIR-V output when it finds a validator: `SPIRV_VAL`
when set, else `spirv-val` on `PATH`. Without one it skips validation, unless `KHAOZ_REQUIRE_SPIRV_VAL=1`, which
turns a missing validator into a refusal. A `SPIRV_VAL` that names a missing file is always a refusal.

### CI

The Product CI Linux job and the `ci` workflow's build job run the tool tests, so both install the distro
`spirv-tools` package and set `KHAOZ_REQUIRE_SPIRV_VAL=1`. Since `KhaozEngine.Gpu` and `KhaozEngine.Render2D`
compile shaders, every job that builds a project referencing them calls the
[`slangc-cache`](../.github/actions/slangc-cache/action.yml) action: those two jobs, every building leg of
`cross-platform-gpu.yml`, and the shader-compiling jobs of `foliage-conformance.yml`, `gpu-hosted-bench.yml`
and `tooling-validation.yml`. It points `KHAOZ_SLANGC_CACHE` at a folder under the runner's temp directory and
caches it keyed on the runner OS, architecture and the hash of the pin file, so a pin change starts a fresh
cache. A job that checks the repository out below the workspace passes the pin file's path as `pins`, and a job
that may check out a ref from before the shader build skips the action when the ref lacks it. In a sharded GPU leg only the primary shard
saves the cache, so a leg's shards never race to write one key. The tool tests resolve the real slangc
inside the default test filter, so those jobs need network on a cache miss.

## Loading a program

`IGpuResourceFactory.CreateShaders(GpuShaderProgram)` turns a bundled program into a shader set that a graphics
pipeline names like any other.

- Vulkan hands each stage's SPIR-V to `vkCreateShaderModule` through the device's shared module cache, so two
  programs with the same stage bytes share one module. The entry point is `main` because slangc names every
  SPIR-V entry point `main` unless `-fvk-use-entrypoint-name` is passed, and the build step never passes it.
- Metal compiles each stage's bundled MSL at runtime with `newLibraryWithSource`, under the same pinned options
  as the GLSL path (language 3.2, fast math, preserve invariance off), and takes each function by its Slang entry
  point name. There is no `.metallib`, because macOS caches compiled libraries across processes. The index
  table every bind resolves through comes from the bundle's bindings: each binding is visible to both stages at
  its Metal index, in the buffer, texture or sampler table its kind selects. The table's layout shape has one
  element per binding, which the binding rule below guarantees, so Metal's own layout-shape check always passes
  for a program that passed it.
- Direct3D 11 compiles each stage's bundled HLSL at runtime with FXC (`vs_5_0` and `ps_5_0`), from its Slang
  entry point name, under the same flags as the GLSL path. Each stage's DXBC goes through the disk cache under
  its own key, which covers the stage's HLSL, entry point, profile and effective flags, so two programs with
  the same stage share one entry. The vertex input signature gets the same contiguous `TEXCOORD` check as a
  GLSL pair.

A program's bindings and a pipeline's resource layouts match one to one on every backend. Layout element M of
the layout at set N is binding M of set N, so:

- In each set a program uses, its bindings run from 0 with no gap, and no two parameters share a set and
  binding. The build step refuses any other program with `ManifestInvalid` naming the parameter, and
  `GpuShaderBundle.Load` refuses a bundle carrying one with reason `BundleCorrupt`, the program id as `Label`,
  and the `Set` and `Binding` it stopped at.
- Graphics pipeline creation, before any native work, requires every binding to have an element of its
  `GpuResourceKind` at its set and binding, and every declared element to have exactly one binding. A set the
  program does not read is declared as an empty layout, and trailing empty layouts are allowed. Any other
  difference, such as an extra trailing element or a non-empty layout the program never reads, throws
  `ShaderValidationException` with reason `BundleLayoutMismatch`, the program id as `Label`, and the first
  unmatched `Set` and `Binding` in set then binding order. On Metal this check runs before the layout-shape
  check, so a program's own refusal is the one a caller sees.

The rule is exact so a program and layout pair that creates a pipeline on one backend creates it on every
backend. Without it Vulkan would accept an unread element that Metal's layout-shape check refuses.

Direct3D 11 binds by register, and a program's HLSL names the registers slangc assigned, so a pipeline also
checks that they agree with the engine's register rule (`D3D11RegisterScheme`): each kind takes the next
register of its file in layout order, and set N's registers start after every register the layouts before it
use. After the binding check passes, any binding whose bundled HLSL register differs from the register its
position gives throws `ShaderValidationException` with reason `D3D11RegisterMismatch`, the program id as
`Label`, and the first such `Set` and `Binding` in set then binding order. Without the check the pipeline
would bind the wrong resource with no error. Because the bindings match the layouts one to one, the rule gives
each binding its rank in set then binding order among the bindings of its register file (`b` for uniform
buffers, `t` for read-only textures, `s` for samplers). slangc numbers each register file in declaration
order, so within each register file a program declares its parameters in set then binding order. Parameters
of different files may interleave freely: the sprite program declares its set 1 buffer before its set 0
texture and sampler. The build step checks the rule and refuses a program that breaks it with
`ManifestInvalid` naming the parameter, so only a bundle the build step did not write can meet the runtime
refusal.

A `.slang` program also follows the Direct3D 11 varying rules, because FXC matches input layouts by semantic,
assigns each stage's registers in declaration order, and Direct3D 11 links the stages by register. A user
varying is a vertex input, vertex output or fragment input that is not a system value (`SV_`).

- Every user varying carries the semantic `TEXCOORD<location>`, where the location is its Vulkan location.
  The input layout names vertex location N `TEXCOORDN`, and slangc emits no semantic for a field that declares
  none, which FXC rejects.
- The vertex output and the fragment input declare their user varyings in ascending location order, so the
  same location lands in the same register in both stages.
- The vertex output and the fragment input declare `SV_Position` after their user varyings. With the position
  first in one stage only, FXC places the first varying in a different register in each stage.
- A vertex stage with user varying outputs declares every output, the position included, in its return value
  (a struct with the position as its last field). FXC's register order for outputs split between `out`
  parameters and the return value is unverified, so the build step refuses that shape, and a position `out`
  parameter beside any user varying output, instead of guessing.

FXC runs only on Windows, so the build step checks all four rules on every program and refuses one that breaks
any of them with `ManifestInvalid`, naming the entry point and the varying. Without the check a program that
passes on macOS and Linux would fail only on Direct3D 11. The check reads the SPIR-V reflection, because
slangc's HLSL reflection numbers varyings in declaration order and ignores `vk::location`. slangc gives a
system-value parameter no binding, so a bindingless `SV_Position` parameter counts as the vertex output or the
fragment input by stage.

A manifest program with `"vertexPreciseMath": true` gets the same precise policy as a precise GLSL pair:

- The build step compiles that program's vertex stage with `-fp-mode precise -O0` for every target, so no
  optimizer pass reorders or folds its arithmetic. Every other stage and program compiles without those flags,
  so adding a precise program leaves every other program's bytes unchanged.
- `-fp-mode precise` alone changes nothing in slangc 2026.23 output and emits no float-controls execution
  mode, so only `-O0` changes the compiled bytes. Vulkan therefore declares `SignedZeroInfNanPreserve 32` on the vertex entry point
  before module creation, through the same `SpirvPreciseMath.Declare` the GLSL path uses. The pipeline's
  construction identity digests those declared bytes as the stage artifact, since they are what the driver
  compiles, and keeps the bundled bytes as the stage source.
- A Vulkan device without float controls refuses the program with `GpuShaderPolicyUnsupportedException` and
  reason `FloatControlsUnavailable`.
- Metal compiles the precise vertex stage with fast math off, as it does a precise GLSL vertex stage. Every
  other stage keeps fast math on.
- Direct3D 11 compiles the precise vertex stage with the FXC `IeeeStrictness` flag, as it does a precise GLSL
  vertex stage. The flag is part of that stage's cache key.

The construction identity of a pipeline built from a program records the bundled source in place of GLSL. On
Metal each stage's source digest is its bundled MSL (`khaozengine.bundle-msl/1`), the code-generation options
are `frontend=khaozengine.shader-bundle/1` and the `msl.compile` pin, and the stage artifact stays
`Unsupported`, because the runtime compile retains no native artifact. On Direct3D 11 each stage's source
digest is its bundled HLSL (`khaozengine.bundle-hlsl/1`), its artifact digest is the DXBC handed to the
device, its entry point is the Slang entry point name, and the code-generation options are the FXC flags,
profile and entry point with `frontend=khaozengine.shader-bundle/1`.
