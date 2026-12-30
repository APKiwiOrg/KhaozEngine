# Water draw outside the engine

One frame of the water optics test gives a wrong picture on some hosted Windows machines with lavapipe 25.2.5 and
LLVM 21.1.4. This program repeats that one draw with nothing but Vulkan and names the first wrong value in the
fragment shader. It lives on a probe branch for
[issue 2337](https://github.com/APKiwiOrg/KhaozEngine/issues/2337) and never lands.

```sh
cmake -S native/probes/water-draw -B FOLDER -DCMAKE_BUILD_TYPE=Release
cmake --build FOLDER --target khaoz_water_draw
FOLDER/khaoz_water_draw native/probes/water-draw/data OUTPUT_FOLDER
```

It draws `draw.frag.spv` (the fragment that was measured red), `today.frag.spv` (the one main has now),
`trace.frag.spv` (the measured one with twelve extra integer values) and the measured one again. Each picture is
compared with `right.ppm` and `wrong.ppm`. If one of them is not the right picture, or with the word `full` at the
end, it also draws `trace-one.frag.spv` once for each value, which changes the compiled code less.

The values belong to pixel (119,213). They count only while the picture still shows the fault. The program computes
what each value has to be from the position that the shader itself reports.

| File | Content |
|---|---|
| `constants.bin` | The 1,280 byte water block, packed by the engine from the frame packet of the red run |
| `atmosphere.bin`, `frame.bin` | The two other uniform blocks of the set, which this draw does not use for its colour |
| `vertices.bin` | The four corners of the water |
| `field.r32` | The 64 by 2 optics texture, read back from the GPU of the red run |
| `depth.r32` | Depth of the opaque scene, for the depth attachment |
| `scene-depth.r32` | The same as a texture. In the sky it holds the clear value of the engine |
| `opaque.ppm`, `right.ppm`, `wrong.ppm` | The scene without water, the right picture and the wrong one, all of the red run |

`make_trace.py` writes both trace fragments. It adds instructions and keeps every one of the original.
