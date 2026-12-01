# ADR 0036 — Frame-evaluated depth and masked displacement (Issue #138)

## Decision

Add optional `Clip.FrameWarp` and the ordinary native `SetClipFrameWarp` command.
The descriptor is data, not executable code. UI, CLI and MCP share the native
session, validation, transactions and history. No new renderer, timeline clock,
Python execution mode or automatic source execution is introduced.

`FrameWarp` references optional registered Image assets by `depthAssetId` and
`maskAssetId`. Its numeric fields are `depthOrigin` [0,1], `depthX`, `depthY`,
`localX`, `localY` [-0.25,0.25], `spatialX`, `spatialY` [-64,64],
`frequencyHz` [0,30], `phaseTurns` [-1,1]. All are required finite numbers.
Nonzero depth displacement requires a depth asset. The target must be an Image
on a Video track. References participate in native validation and media-in-use
checks. Missing files and unequal original image/map dimensions fail rendering
explicitly; maps are not silently stretched to compensate for a wrong input.

The canonical native evaluator supplies **source ticks before still-image decode
normalization**. This preserves animation through split, trim and clip-speed
changes without another clock. A move retains source phase. Frequency is cycles
per source second; zero frequency allows a static displacement at the chosen
phase. Reproducibility requires the same immutable input media as other clips.

For destination pixel centers `u=(x+.5)/width`, `v=(y+.5)/height`:

```
q = frequencyHz * sourceTicks / 35280000 + phaseTurns
d = depth.red / 255                         # zero when no depth map
m = mask.red / 255 * mask.alpha / 255       # one when no mask
dx = width  * m * ((d-depthOrigin)*depthX*sin(2*pi*q)
                   + localX*sin(2*pi*(q+spatialX*u+spatialY*v)))
dy = height * m * ((d-depthOrigin)*depthY*sin(2*pi*q)
                   + localY*sin(2*pi*(q+spatialX*u+spatialY*v)))
```

The depth term is zero when no depth map exists. Sample the original RGBA at
`(x-dx,y-dy)` using bilinear interpolation in premultiplied encoded-SDR channels,
then return straight alpha. Clamp source coordinates at the canvas edge. Zero
displacement and zero mask copy the original pixel exactly. The mask gates the
whole deformation; it is not an output alpha mask. Depth uses its red channel
and ignores alpha. Render this deformation **before** normal appearance/opacity/
blend. Amplitudes are fractions of the render canvas, so preview quality scales
them naturally. Maps and image use the same existing decode/fit operation.

This is a bounded, composable spatial/temporal primitive, not a growing catalog
of named effects. Python can author its numeric descriptor through the existing
`data` authoring domain; MCP applies the typed command. Existing curve and RGBA
pack authoring stays compatible and unchanged.

## Persistence and capabilities

Use conditional host schema **10** only when a clip has a non-null `frameWarp`.
In schema 10 every clip includes nullable `frameWarp`; all existing required
fields and exact string ticks remain. Strictly reject unknown descriptor fields.
Projects without a warp retain the existing conditional v2–v9 encoding byte for
byte, including after removing a warp. Legacy files load with null warp.
Native capability `16777216` advertises the command, codec and CPU kernel;
the required mask becomes `32636927`. Old hosts fail identity checks rather than
silently dropping an effect. Refresh deployed producer/Hub descriptors together.

Preview frame/window dependency keys include the depth/mask assets and file
stamps. Input metadata caching is bounded and keyed by path and file stamp;
decoded pixels remain owned by existing decoders/caches. Native work is evaluated
in cancellable row batches with O(one frame) working storage, independent of clip
duration. There is no full RGBA frame pack or inline media transfer.

## Acceptance and limits

Cover exact identity/zero-mask, depth dependence, fractional sampling/alpha,
determinism, invalid input, native codec/history/MCP and split/trim/speed phase.
Use the same SharedFrameRenderer for preview/export. Record a representative
1920x1080 several-second shot's time, memory and source/preview/export evidence.
Synthetic tests and generated staging media must stay out of Git.

CPU is the reference implementation. GPU warp, AI depth estimation, occluded
background synthesis and 3D/physics are not delivered by this stage. Edge clamp
can stretch image edges and a single depth layer cannot reconstruct silhouettes
or newly exposed backgrounds. Real-image visual acceptance and physical LIME /
Windows measurements must be reported separately from synthetic/CI evidence.
