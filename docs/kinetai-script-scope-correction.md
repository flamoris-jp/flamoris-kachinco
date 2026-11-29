# Kinetai scripting: owner intent and scope correction

2026-11-29 JST. Owner feedback after PR #133's demonstration.
Status: requirements correction recorded before the shared implementation.
[ADR 0034](decisions/0034-shared-script-authoring.md) and the
[shared authoring guide](shared-script-authoring.md) now describe its development
implementation. The v3 point deformer remains only one partial foundation.

## Problem

The owner expects Misaki/AI and human authors to edit text freely by writing
scripts inside Kinetai, including manual font-to-font morphing and spiral motion.
Automatic font correspondence is not required. Calling a numeric point shader a
complete scripting solution narrowed this requirement incorrectly.

The current AST compiler exposes numeric contexts and whitelisted return fields.
It cannot obtain two glyph outlines, retain/index/edit collections of their
control points, or express correspondence between their contours. Adding more
named effects or output fields alone does not meet the owner's intent. Raising
only the 64-loop or expression-node limits does not provide the missing data API.

## Required authoring capabilities

- Obtain actual shaped outlines from selected text/font or imported Glyph assets,
  including paths, control points, per-unit layout, identities and provenance.
- Use ordinary bounded data structures, indexing, loops and helpers to inspect
  and edit geometry. Authors can construct or replace validated contours, rather
  than only move whichever point the renderer supplies to a numeric callback.
- Access both source and target outline data. The script author can supply contour
  pairing, orientation, starting points and sample/point correspondence, then
  compute interpolation from time. The product must not require an automatic
  correspondence solver before accepting that authored mapping.
- Compose shape editing, point interpolation, fill/stroke/style and per-character
  layout/spiral motion in one inspectable saved program. Different effects are
  compositions over data and primitives, not per-effect native implementation.
- Preserve source/target geometry, correspondence, script, explicit seeds and
  relevant font/source provenance so the result can be saved, reopened, changed
  and rendered again. Ordinary UI/MCP revision guards and Undo/Redo remain shared.

## Execution boundary to redesign

Keep native rendering, canonical time and common preview/export semantics.
Separate the expressive authoring program from its validated rendering result.
Decide explicitly how geometry containers, iteration and time-dependent edits
compile/evaluate; the existing scalar expression IR is insufficient on its own.
A Python syntax label must not imply unsupported ordinary Python data behavior.

Bound real memory, work and output at the execution/result boundaries. Resource
budgets should protect the process without making the existing fixed scalar
callback or tiny unrolled-loop limit the permanent creative ceiling. Any runtime,
IR or persistence contract changes need a follow-up design before implementation.
Existing filesystem/process/network policy does not require hiding glyph data or
forbidding operations on the artwork's point collections.

## Acceptance for the owner's request

1. A Kinetai script obtains Gothic and Mincho outlines for 「あ」, with source and
   target visible and identifiable in its saved inputs.
2. The script author supplies the correspondence explicitly. No automatic matcher
   is required. At p=0 and p=1 the expected endpoint shapes are reproduced; an
   intermediate sample shows interpolated outlines, not image crossfading.
3. The same program combines that geometry with a spiral trajectory and editable
   color/style. A new variation can be made by editing the script/data without
   adding a dedicated native effect or an external movie renderer.
4. Save/reopen, seek, Undo/Redo, companion/host preview and native export preserve
   that result and its inputs. Unsupported input or excessive work fails clearly.

PR #133 must remain a draft while its scope is reconsidered. Its passing point
shader tests demonstrate only that partial implementation, not acceptance of
this broader request. No new expressive API or font morph completion is claimed.
