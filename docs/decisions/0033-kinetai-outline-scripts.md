# ADR 0033 — Scripted glyph outline deformation

Status: partial implementation candidate, scope reconsidered after owner feedback
on 2026-11-29. Not released and not sufficient acceptance of the owner's scripting
request. See [scope correction](../kinetai-script-scope-correction.md).

## Requirement and boundary

An author/AI must express glyph bending, waves, twisting, stretch and spiral motion
inside Kinetai's saved script. The shared native renderer, not an external Python
movie generator, must evaluate that script for companion, host, frame, RGB/mask
and final export. Glyph continues to own the source shapes; Kinetai owns their
animated deformation and placement. No new renderer, clock, transport or history.

## Contract

Keep existing literal v1 and animate-only v2 programs unchanged. Add program v3:
`{version:3, outputs:{...}, deform:{x:expression,y:expression}}`; `deform` is optional.
Existing `animate(t,duration,i,n,seed)` additionally accepts `scaleX`, `scaleY`,
`shearX`, `shearY` (v3). Optional
`deform(t,duration,i,n,seed,x,y)` returns glyph-local coordinates in em units:
input/output coordinates are divided/multiplied by the saved fontSize, about the
existing glyph pivot (Glyph design-cell center; ordinary text shaping baseline).
Either entry point may be omitted; its identity is used. Missing deform axes
retain that input coordinate. Helper functions, math and bounds stay AST-only.

Deformation precedes motion. Uniform scale multiplies the 2x2 matrix
`[[scaleX,shearX],[shearY,scaleY]]`, then rotation and translation apply. Defaults
are scaleX/scaleY=1 and shearX/shearY=0. Signed axis scale permits mirroring.
No unrestricted Python or per-frame Python execution is introduced.

Both platform adapters extract the actual cached native outline into shared
numeric M/L/C/Z geometry. A shared native sampler (8 line intervals, 16 cubic
intervals) applies the point program and closes the same contours; both adapters
draw that result including the same stroke, shadow, fill and opacity. The ordinary
no-deformation path preserves existing rendering. No outline accumulation across
frames: seeking re-evaluates immutable source geometry. This is bounded sampled
warping, not arbitrary SVG or an automatic correspondence solver between fonts.

Preserve document v1/v2 and host schema 8: the independently versioned nested
program rejects unsupported v3 on old readers. Add capability 2097152 and require
the matching native package. Source + IR use existing edit/Undo/Redo/persistence
and MCP compile_script/edit_composition/SetTextComposition commands.
The existing five-field C motion query rejects v3 rather than silently omitting
its deformation/axis effects; the complete renderer consumes v3 internally.

Bounds: combined 1024 expression nodes, depth 32, program/source 64 KiB and
existing 2 million expression visits per rendered frame; additionally at most
131072 sampled outline points per frame. Deformed coordinates must be finite,
within 32 em and 16384 source pixels. Axis scale/shear finite within +/-1000.
Budget/domain errors fail the frame visibly. Contours, colors, occurrence IDs and
source provenance remain intact; no crossfade is represented as outline morphing.

## Acceptance

- Compile old scripts byte-equivalently; reject forbidden code and invalid v3 IR.
- Compile point and motion functions together; validate identity and missing axes,
  branch defaults, helper/loop limits and shared node/frame budgets.
- Actual native pixels change with a non-affine point script for ordinary text
  and outlined Glyph; identity remains stable and same-tick seeking is deterministic.
- The same deformation reaches Windows D2D and Linux Cairo, including shadow and
  stroke. Windows WARP/build evidence is separate from physical GPU acceptance.
- Source, deformation IR and transforms survive text/host save/reopen and Undo/Redo.
- A real CLI native render/export example demonstrates deformation plus spiral.
  Media evidence lives outside Git; only scripts and small symbolic fixtures commit.

Automatically morphing different font outlines, topology matching and design-font
synthesis are not delivered by this slice. They require explicit target geometry
and correspondence rather than an implied capability of arbitrary Python.
