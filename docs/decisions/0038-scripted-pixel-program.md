# ADR 0038 — Frame-evaluated programmable pixels

## Decision

Add a bounded symbolic pixel API to the existing supervised WASI authoring runner.
Python runs once to construct a numeric straight-line program, not once per pixel
or frame. Normal Python loops/functions can author/unroll this program. Source,
seed, numeric instructions and explicit registered Image references are retained.
Opening a document never executes Python. No user GLSL/HLSL/SPIR-V is compiled.

Native validates and executes one immutable `kachinco-pixel` v1 program. The
repository-owned Vulkan/D3D11 shaders interpret the same validated instruction
set. A new algorithm is numeric program data, not a new named native effect.
The CPU interpreter remains the reference and recovery path. Managed code only
owns devices, decoder inputs and publication; it does not evaluate pixel math.

Each of at most 128 instructions defines one float4 register. Arguments refer
only to earlier registers. Operations include constants, UV/time/size, registered
input sampling, channel/vector construction, arithmetic, bounded sine/cosine,
floor/absolute/square-root/min/max and seeded integer noise. Python conditionals
cannot branch on symbolic values. Runtime recursion, jumps, loops, dynamic memory,
atomics, host I/O and arbitrary shader source do not exist in the executable IR.
At most 32 sample instructions and 268,435,456 instruction-pixels per frame are
admitted, in addition to the existing 256 MiB device/transfer payload budget.
All intermediate values are finite, sanitized to [-16384,16384]; invalid division
returns zero. Math and sampling semantics are specified in docs/pixel-program.md.

UV denotes pixel centers in normalized coordinates. Image sampling clamps edges
and interpolates premultiplied alpha, returning straight normalized RGBA. Exact
texel reads preserve transparent RGB. Source time is the existing native clip
source tick (including trim/split/speed), converted to seconds for the program.
There is no wall clock or separate animation timeline. Seeded noise is explicit.

`Clip.PixelProgram` is optional program JSON. Native `SetClipPixelProgram` shares
validation, transactions, Undo/Redo, MCP and CLI. Conditional host schema 11 writes
the property; no-program projects retain the previous conditional v2–v10 output.
Programs may sample the current decoded Image/video/MaskedVideo clip plus at most two explicitly
registered static Images of the same original dimensions. Asset dependencies,
unregistration guards, preview keys and clip downloads include these references.
KineticText source clips are outside this slice. The program runs after existing FrameWarp and before ordinary layer composition.
Shared preview, capture, clip download and export use the same native interpreter.

Reuse the owned compute-device implementation and Auto/CPU/GPU policy. A program
failure never publishes partial GPU bytes; Auto replays the exact input on CPU,
GPU requires success and cancellation remains cancellation. Charge program storage
as well as pixel/upload/readback buffers. Report program evaluations and device
separately from warp, composition and encoding. Software compute is validation,
not physical acceleration. This slice uses the existing array/readback boundaries;
GPU-resident multi-pass chaining is not claimed.

## Acceptance

Protect malformed IR, invalid forward references/opcodes/nonfinite constants,
sample/instruction/work budgets, duplicate JSON keys, missing Image references,
provenance, schema compatibility, Undo/Redo and trim/split/source-time semantics.
Run CPU/software-compute parity (target <=2 bytes/channel on defined fixtures),
native sanitizers, actual WASI authoring, shared preview/export, Windows packaging
and Docker update acceptance. Exercise waves, finite-tap blur, color and procedural
noise using the same interpreter without effect-specific runtime code. Require
a physical LIME program export before claiming GPU execution.
