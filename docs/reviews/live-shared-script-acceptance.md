# Shared script live acceptance — LIME, 2026-11-29

## Deployed build

CLI 0.1.5, source `b6f177c4e5dd2400922e4a40360a83b24e920bc2`, was installed
through Updater job `job-d28c925421edbb7bd2d012b0b0e747e2`; verify-running succeeded.
The operator refreshed the mounted Hub descriptor and ChatGPT plugin. All 19
tools were discovered; guarded edit_batch accepted RegisterKineticText.

The preceding 0.1.4 rollout exposed an adapter gap: AI could author geometry but
could not register the project's first KineticText asset. ADR 0035 and 0.1.5 close
that path without permitting generic RegisterMedia or caller filesystem paths.

## Actual MCP checks

- author_script, domain data: ordinary lists, helpers and 1000 loop iterations
  returned count 1000, square sum 332833500 and last value 998001.
  Runtime: cpython-3.15.2-wasi/wasmtime-51.0.0.
- text_outlines returned native Noto Sans/Serif CJK JP 「あ」 shapes, each with
  three contours. These are installed font outlines, not newly generated
  FLAMORIS Glyph designs.
- Live WASI authoring produced a four-second composition with 32 held geometry
  states (8 fps), 64 arc-length samples per contour, explicit topology pairs,
  color changes and a growing elliptical spiral. Original cubic contours are
  retained at endpoints. Native 64-pixel outline coordinates were normalized to
  the 1000-em Glyph geometry contract by a second live WASI authoring pass.
- The shared runner also generated 17-sample Y motion and 17-sample incoming/
  outgoing opacity curves in the effect/transition domains. These were applied
  through ordinary native property automation.
- One six-command batch (RegisterKineticText, CreateSequence, AddTrack,
  InsertClip, two SetClipPropertyCurve commands) passed dry-run and committed.
  Undo restored the exact original serialized project; Redo restored the proof.
- The project grew from 34 sequences/335 assets to 35/336. Existing content
  matched after allowing the expected conditional schema 7→8 transition and
  new null defaults. No original scene or asset was edited.
- project_save succeeded at revision 6. preview_frame returned the native
  composited frame at two seconds (960×540). Saving was verified; reopening this
  newly saved proof on the physical desktop was not part of this live check.

## Native export evidence

Sequence `781a0000-2026-4111-8111-000000000010`, revision 6.
Export job `f01bb364-0a06-4af4-8f97-f6fe756a98bd` completed and published:

`/data/projects/workspace/projects/gravity-green/exports/sequence-781a0000202641118111000000000010-rev-6-job-f01bb3640a064af48f97f6fe756a98bd.mp4`

- 1920×1080, 30 fps, 4.000 seconds, 120 H.264 frames; AAC audio.
- Actual encoder h264_vaapi, /dev/dri/renderD128, CQP 20; CPU composition:
  120 CPU frames, zero GPU composition frames. Total export 4856 ms.
- Downloaded via two bounded export_read chunks, checked offsets and total size.
  281005 bytes; local SHA-256
  `bb4c0e97bf64325a4bc32adaa7efefdf8d42ddf73c6806417df94c7cd40ef23d`.
  This API supplies no server hash; the digest identifies the downloaded file.
- ffprobe confirmed dimensions/timing/frame count, and strict FFmpeg decoding
  completed without errors. FFmpeg inspected the native export; it did not
  render or substitute the text animation.
- Delivered as LIME_Native_Script_Morph.mp4 outside Git. This is a short technical
  proof, not the completed original music video.

## Remaining limits

The initial geometry result repeated full source in all 32 clips; adding that to
the large existing project made get_project fail at the desktop transport.
The committed mutation was not replayed. Undo confirmed the original project;
deduplicating source metadata (one retained copy, identical geometry/timing)
allowed get_project to succeed. The original full source/inputs/result remain
in the separately retained authoring archive. Transport limits were not relaxed.

The proof uses manually paired contours and held geometry states, not automatic
font correspondence or 30-fps continuous outline generation. Physical Windows
interaction and reopening the final proof remain separate acceptance items.
