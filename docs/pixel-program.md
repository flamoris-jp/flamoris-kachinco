# Programmable pixel effects

This development slice adds one numeric interpreter shared by native CPU,
Vulkan and D3D11. Programs describe algorithms; they are not named effect presets.
Python authors the program once in the existing WASI sandbox. Each frame executes
only the validated numeric program over the source image/video before composition.
No Python, external movie generator or user shader compiler runs per frame.

## Author and apply

Use `author_script` with domain `pixel`, or CLI `script run --kind pixel`.
`pixels()` constructs a symbolic builder available inside that guest:

```python
def build(inputs):
    p = pixels()
    uv = p.uv
    offset = p.sin(uv.y * 18 + p.time * 2) * 0.015
    return p.program(p.sample(p.rgba(uv.x + offset, uv.y, 0, 0)))
```

The result is `kachinco-pixel` v1 numeric data. Apply the result JSON string with
ordinary `SetClipPixelProgram(sequenceId,clipId,pixelProgram)` or `script apply`.
Null clears it. Both edits use the shared native history. Source/seed and numeric
code persist; reopening does not execute source. Programs select host schema 11;
clearing the last program restores the prior conditional v2–v10 file format.
Older applications cannot read schema 11: update readers before opening it.

References: [wave](examples/shared-script/pixel-wave.py),
[nine-tap blur](examples/shared-script/pixel-blur.py),
[animated smooth noise/fog](examples/shared-script/pixel-fog.py).
All three use the same instruction set and shader, with no native effect changes.

## Symbolic API

Expressions contain four floats. Scalars broadcast to all four channels.
`.x/.y/.z/.w`, `.r/.g/.b/.a` and `[0..3]` extract/broadcast a channel.
`rgba(r,g,b,a)` constructs channels from each argument's first component.
`uv` is normalized pixel-center XY, `size` is width/height/1/1, and `time` is the
existing clip source tick converted to float32 seconds, including trim/split/speed.

Arithmetic supports `+ - * /`, unary minus and constant integer powers 0–8.
Functions: `sin`, `cos`, `floor`, `fract`, `abs`, `sqrt`, `minimum`, `maximum`,
`clamp`, `mix`, `step(edge,value)`, `smoothstep(low,high,value)`, and
`select(condition,yes,no)` (componentwise condition >0). `noise(uv)` hashes the
floored XY lattice using the explicit program seed and broadcasts a value in [0,1].
Smooth noise can be authored by interpolation, as shown in the fog example.
Sine uses the shared bounded range-reduced polynomial, not platform libm/intrinsics.

Python functions and finite loops author/unroll numeric instructions. A symbolic
expression cannot serve as a Python `if` condition. `select`/`step` express runtime
choices. Output-reachable and unused authored instructions share the same limit;
reuse expressions instead of creating arbitrarily large intermediate graphs.

`sample(uv,image=0)` reads the current source. Slots 1 and 2 reference optional
registered static Images supplied by `program(color, inputs=[image_id,...])`.
Source clips may be Images, ordinary videos or MaskedVideo on a Video track.
KineticText pixels are not accepted as the source in this slice. Extra inputs must
have the same original dimensions as the source, including in reduced previews.
Missing/unregistered/mismatched inputs fail visibly, never as transparent black.

Sampling clamps normalized coordinates to the image edges and interpolates
premultiplied alpha, returning straight RGBA. Positions within 1/1024 pixel of a
texel center snap to it, preserving exact identity reads and transparent RGB
despite normalized float32 coordinate rounding. Output is clamped to [0,1] and
rounded half-up to RGBA8. Operations sanitize each resulting component to finite
[-16384,16384], including `time`; very long source times above 16384 seconds reach
that bound. Division with |denominator|<1e-8 returns zero; sqrt clamps negatives.

## Bounds and backend

Limits: 128 instructions, 32 sample instructions, 2 extra Images, 128 KiB program
JSON and 64 KiB retained source. A frame admits at most 268,435,456
instruction-pixels. Coordinates/intermediate values, dimensions and operands are
validated natively. Constants are finite and bounded to [-16384,16384]. Loops,
jumps, forward references, unknown opcodes/fields, duplicate keys and shader code
do not enter the executable representation. Guest validation is never authority.

Preview/export/capture own their program backend, reusing the existing compute
device/resource implementation. The existing `--warp-backend auto|cpu|gpu` selects
both geometric warp and pixel-program policy, with separate instances/statistics.
Auto admits physical GPUs only and replays exact input buffers on CPU after a
native device failure. GPU requires success; invalid data and cancellation do not
turn into fallback success. CPU is also available without a Vulkan loader.
Native program validation/handle memory is bounded separately from device payload.
The existing 256 MiB compute budget includes pixel buffers, uploads/readback and
the padded instruction/wave storage (at least 4096 bytes per table).

Metrics add `Composition.PixelProgram` beside `Composition.Warp`: actual backend,
device, CPU/GPU evaluations, charged payload, initialization and readback-inclusive
render time, and fallback reason. No CPU/GPU speedup or zero-copy claim follows
from a selected mode. Each clip still crosses the existing array/readback boundary;
keeping multiple effects/composition resident on the GPU is separate work.

## Numeric IR v1

The object has exactly `format`, `version`, `source`, `seed`, `inputs`, `code`,
`output`. Every instruction has eight numeric entries. Entry 0 is opcode; entries
1–4 are operands, all unused entries are zero. Each instruction writes one float4
register indexed by its array position. References must address earlier registers.
Constants place four finite floats in entries 4–7. `output` selects one register.

| Opcode | Meaning | Used operands |
| --- | --- | --- |
| 0 | Float4 constant | Four values in entries 4–7 |
| 1, 2, 3 | UV, time, size | None |
| 4 | Sample | Register in 1, image slot in 2 |
| 5 | Channel/broadcast | Register in 1, channel in 2 |
| 6 | Construct RGBA | Four register indices in 1–4 |
| 7–12 | Add, subtract, multiply, divide, min, max | Registers in 1–2 |
| 13–20 | Sin, cos, floor, abs, sqrt, noise, negate, fract | Register in 1 |
| 21 | Step | Edge and value registers in 1–2 |
| 22 | Select | Condition, yes and no registers in 1–3 |

CPU/software-compute fixtures target <=2 bytes/channel parity; exact texel reads
are byte-exact. Procedural discontinuities and float32 arithmetic are explicit
semantics, not a promise of bitwise equality across arbitrary physical drivers.
Record physical device and real program executions separately from WARP/lavapipe.
