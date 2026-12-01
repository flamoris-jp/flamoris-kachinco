# Frame-evaluated depth and masked warp

Development CPU / optional GPU implementation for [#138](https://github.com/flamoris-jp/flamoris-kachinco/issues/138).
Image, depth and mask remain ordinary registered Image assets. The project stores
their IDs and a small motion descriptor; it does not store a generated frame per
video frame. Preview and MP4 export share native CPU reference semantics with optional D3D11 (Windows) or Vulkan (Linux) compute.

## Apply and edit

Import the original image and optional depth/mask through ordinary media import
or MCP media upload. All referenced images must have the same original dimensions.
Use PNG for scalar maps when possible. Depth reads the red channel (black=0,
white=1); mask weight is red multiplied by alpha. Black/transparent mask pixels
are unchanged. A missing mask means full coverage.

Apply to an Image clip on a Video track using ordinary guarded `edit_batch`, or
`kachinco edit apply movie.fkproj --commands edits.json --output warped.fkproj`:

```json
{"commands":[{"type":"SetClipFrameWarp","sequenceId":"SEQUENCE_UUID","clipId":"CLIP_UUID",
  "frameWarp":{"depthAssetId":"DEPTH_ASSET_UUID","maskAssetId":"MASK_ASSET_UUID",
    "depthOrigin":0.5,"depthX":0.025,"depthY":0,
    "localX":0.005,"localY":0.008,"spatialX":0,"spatialY":1,
    "frequencyHz":0.5,"phaseTurns":0}}]}
```

Resubmit the descriptor to change strength, speed, spatial variation or phase.
Set `frameWarp` to `null` to clear it. Both operations share Undo/Redo and can
participate in an atomic batch/dry run. Neither operation changes clip placement,
audio, property automation or source files. No dedicated GUI panel is added.
MCP descriptors must be refreshed when the new producer is installed.

| Field | Meaning |
| --- | --- |
| `depthAssetId`, `maskAssetId` | Registered Image IDs or null; nonzero depth motion requires depth |
| `depthOrigin` | Stationary depth plane, 0–1 |
| `depthX`, `depthY` | Depth displacement amplitudes, fractions of canvas width/height, −0.25–0.25 |
| `localX`, `localY` | Local displacement amplitudes, same units/bounds |
| `spatialX`, `spatialY` | Wave cycles across width/height, −64–64 |
| `frequencyHz` | Temporal cycles per source second, 0–30 |
| `phaseTurns` | Phase offset in turns, −1–1 |

All fields are required. The existing isolated Python authoring `data` domain can
generate this numeric descriptor: [example](examples/shared-script/frame-warp.py).
Apply the returned data with `SetClipFrameWarp`; loading a project never executes
Python. The complete `source`/inputs/runtime authoring document can be kept as
ordinary authoring provenance outside the project when using Python.

Source-time motion is preserved when splitting or trimming. Playback speed also
changes motion speed. Preview quality scales the normalized amplitude with the
canvas. Sampling clamps at the edge; it cannot invent occluded background or
turn a single illustration into a full 3D object. See [ADR 0036](decisions/0036-frame-evaluated-warp.md)
for equations, alpha/sampling and conditional schema 10 compatibility.

## Verification

`FrameWarpTests` covers native pixel behavior, typed MCP/history, conditional
save/reopen, split/trim/speed continuity, dimension/missing-input failures, map
dependency invalidation, real image decode/export and clip download. Native
`native_frame_warp_contracts` also runs under address/undefined-behavior sanitizers.

For a reproducible 1920×1080 three-second/90-frame synthetic shot:

```sh
python test/cli/frame-warp-smoke.py /path/to/kachinco /new/output-folder cpu
```

The script creates all temporary PNG/maps/projects/media, edits through the CLI's
guarded MCP adapter, reopens/validates, checks unchanged pixels outside the mask,
exports MP4 and compares its decoded pixels with preview. It records encoding
metrics and the maximum individual reaped child RSS (not total concurrent memory).
It needs Python and FFmpeg; no image-generation service or model is required.

Initial Linux development-host result: 90 frames, export wall **11.50 s**,
native frame rendering **9.38 s**, persisted project **3,585 bytes**, RGB mean
absolute preview/decoded-H.264 error **1.40/255**. Maximum individual child RSS was
**663,296 KiB**; this includes codec/runtime processes and is not the warp kernel's
working set. This was a synthetic testsrc image with a horizontal depth ramp and
half-frame mask; no comparison with the previous implementation was measured.

Real artwork/silhouette quality and physical LIME/Windows GPU performance remain separate acceptance. The CPU implementation does not promise real-time
preview or a specific speedup. Existing RGBA frame packs and property curves
continue to work.

## GPU selection and evidence

`Auto` tries a physical GPU, runs a small CPU/parity probe, and uses the same
retained inputs on CPU after any GPU failure. Software devices are excluded.
`Cpu` always uses the reference kernel. `Gpu` requires a validated GPU and fails
explicitly when unavailable. These settings are rendering preferences; they do
not change the project, timeline, encoder or compositor settings.

```sh
kachinco gpu warp-check
kachinco render frame movie.fkproj --time 1 --output gpu.png --warp-backend gpu
kachinco export movie.fkproj --output cpu.mp4 --encoder cpu --warp-backend cpu
kachinco export movie.fkproj --output gpu.mp4 --encoder cpu --warp-backend gpu
```

For physical-GPU acceptance, run `python test/cli/frame-warp-smoke.py /path/to/kachinco /new/gpu-folder gpu`. The script requires 90 successful GPU evaluations and refuses to accept fallback as a GPU result.

The exported metrics `composition.warp` report actual CPU/GPU evaluations,
backend/device, charged pixel/table/upload/readback payload, initialization,
CPU/GPU render times and sticky fallback reason. These counts are per warped
layer, not necessarily per output frame. GPU render time includes host comparison,
needed uploads, preparation, dispatch and readback. Encoding remains independent.
There is no zero-copy claim. GPU results permit one byte/channel difference;
zero displacement/zero mask remain exact. See [ADR 0037](decisions/0037-gpu-frame-warp.md).

A Linux installation needs `libvulkan1`, matching Mesa/AMD Vulkan drivers and
access to the configured DRM render node. Build hosts additionally need
`libvulkan-dev` and `glslang-tools`. Windows uses the existing D3D11 runtime and
requires FP64 support. No shader compiler or untrusted shader is run at runtime.
The updater image includes Vulkan/Mesa, keeps the existing render-node/group
configuration and adds `WARP_BACKEND=auto|cpu|gpu` (default auto). Its startup
physical-device compute/parity probe is reported in health metadata. The headless
`get_project` context also exposes a lazily cached `startupWarpProbe`; this is a
startup diagnostic, not an assertion that a device cannot fail later.

Native `native_frame_warp_gpu_contracts` and managed `FrameWarpGpuTests` run real
compute via explicitly selected WARP/lavapipe for correctness. They never count
software execution as hardware acceleration. Physical GPU timing must be measured
separately; the CPU timing above is not a measured GPU speedup.
