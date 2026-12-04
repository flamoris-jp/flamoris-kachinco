# Track reorder and trim acceptance (#147, #148)

Use a saved copy of the current production project for first physical acceptance.
Do not replace an executable while an editor is using it or discard unsaved work.

## Track order

- Drag the `↕` name area below V1/V2's enable checkbox to the upper/lower half
  of another video header. The gold insertion line identifies the destination.
- Check the selected clip, all timings, media references, enabled state and automation
  survive. V/A/S/M numbers follow displayed positions; track names and IDs stay stable.
- Confirm compositing order changes in preview and export, and Undo/Redo plus
  save/reopen preserve the order. Audio/subtitle/edit-note tracks can be reordered
  within their own kind; dropping on another kind or a `+` row does not edit.
- Cancel with Escape and drag outside the rows. The original order must remain.

## Clip duration and magnets

- With snapping on, trim within 8 DIPs of another edge/playhead. The gold edge
  and `Snap` feedback must show the snapped range before releasing. The committed
  clip must stay in that same range.
- With snapping off, nearby targets must not attract the edge.
- Overshoot a neighboring clip, source start/end, sequence end and minimum length.
  The gold marker/limit feedback must stop at the allowed boundary, and drop must
  commit that visible range without jumping back. Neighboring clips stay put.
- With the playhead exactly on a clip edge, drag the trim handle. The playhead
  remains visible but must not intercept clip editing; ruler/empty-lane scrub works.
- Check both ends at normal zoom, zoomed out and the physical 175% display scale.
  Very short clips retain their true time width; each end gets half the width at most.
- Undo/Redo and save/reopen must preserve the range and source/automation mapping.

Automated coverage: `TimelineGestureTests` and `TimelineGestureChecks` (Windows
smoke) exercise native history, preview/cancel/commit, hit testing, snap on/off and
source/neighbor limits. These do not replace physical high-DPI/export acceptance.
