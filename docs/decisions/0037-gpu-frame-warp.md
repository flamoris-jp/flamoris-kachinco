# ADR 0037 — Optional GPU evaluation of the existing frame warp

## Decision

Keep ADR 0036's descriptor, file format, source time and native CPU oracle.
Add an optional native compute backend: **D3D11** on Windows and **Vulkan 1.0**
on Linux. The latter uses the ordinary Mesa/AMD driver through a DRM render node,
independent of VAAPI encoding and of Windows-only D3D11 composition.
No Python, external FFmpeg effect, second project/evaluator or user shader is run.

Both shaders implement the same bounded inverse displacement, exact zero/mask
copy, edge clamp and premultiplied bilinear sampling. Require shader double
precision. Native CPU preparation evaluates global phase and separable sine/cosine
tables in O(width+height); the GPU performs per-pixel displacement and sampling.
Sine addition is mathematically equivalent to the CPU formula, with permitted
rounding tolerance **one byte per channel** on deterministic parity fixtures.
Zero deformation/zero mask must be byte-exact, including transparent color bytes.
No project data or schema changes. Native capability 33554432 advertises the GPU
API; required managed mask becomes 66191359. Old packages fail capability checks.

## Execution, ownership and diagnostics

`Auto`, `Cpu`, and `Gpu` warp preferences are transient rendering options, separate
from composition and encoding. Auto admits physical GPUs only; software devices
are explicitly enabled solely by native/managed validation tests. Gpu requires a
working GPU and reports a failure instead of silently returning CPU pixels.
Auto falls back to the exact retained input frame on initialization, allocation or
GPU execution failure, then remains on CPU until explicit reselection/new export.
Cancellation is never converted to fallback/success. Failed/partial GPU bytes are
never published. Invalid caller buffers/parameters remain errors in every mode.

An owner keeps one device, bounded reusable source/depth/mask/output resources,
upload/readback storage, constants and phase tables. Budget every payload, including
CPU copies used for input comparison, before allocation. Unchanged static inputs
stay on the device; compare the retained upload bytes before skipping a transfer.
Resize drains prior work, releases the old canvas, then allocates the new one.
Native calls are serialized by the managed owner. GPU completion uses a bounded
wait; cleanup follows driver-required completion/device-loss rules. Driver calls
are not a promise of hard real-time cancellation on a hung graphics driver.

Interactive preview owns/reuses its warp backend and releases it with the preview
source. Each export owns an independent warp backend. One-shot frame captures own
and dispose their temporary backend. Plain SharedFrameRenderer retains the CPU
default unless an owned backend is supplied; no hidden static GPU singleton.
Export metrics distinguish warp CPU/GPU frames, actual device/backend, charged
payload, transfer/dispatch time and sticky fallback reason from composition and
video encoder statistics. Never count a Vulkan CPU implementation as GPU use.

Linux dynamically loads libvulkan.so.1; missing runtime/device/FP64 is an ordinary
unsupported result, not a loader failure for the whole CPU editor. Compile the
repository GLSL to SPIR-V during build and embed it in the native library. No
driver/shader compiler or network is required at runtime. Package the Mesa Vulkan
runtime, preserve existing DRM-node/group settings, and do not expose /dev/kfd,
privileged containers, host filesystem or unrelated device nodes.

## Verification and acceptance

Native parity/lifetime tests execute actual compute through Windows WARP and
Linux Mesa lavapipe, explicitly reported as software correctness validation.
Cover identity, alpha, masks/depth, cache invalidation, canvas changes, invalid
input, resource bounds and no-hardware handling. Managed tests inject controlled
backend failures to protect exact same-frame recovery, cancellation and metrics.
Compare full-HD CPU/GPU output and repeated renders on a physical AMD GPU before
claiming acceleration. Record actual device/driver, readback-inclusive timing,
quality tolerance and memory; software execution is not a performance result.
No zero-copy, real-time playback or speedup is claimed before measurement.
