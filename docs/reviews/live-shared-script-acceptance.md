# Shared script live acceptance — LIME, 2026-11-29

CLI 0.1.4 was installed through Updater job
`job-dd49b6f271393a9a207845b40d873719`; application health passed. The operator
refreshed the mounted Hub descriptor and client discovery. The 19-tool producer
connected without schema mismatch. Its saved project reopened with 34 sequences
and 335 assets (282 Image, 43 Mov, 10 Wav).

## Actual MCP checks

- `author_script`, domain data: normal lists, helper function and 1000 loop
  iterations returned count 1000, square sum 332833500 and last value 998001.
  Runtime identity: cpython-3.15.2-wasi/wasmtime-51.0.0.
- `text_outlines` returned real native shapes for Noto Sans CJK JP and Noto Serif
  CJK JP 「あ」, each one unit with three contours in its path.
- `author_script`, domain kinetai: generated a validated four-second composition
  with 32 geometry clips, explicitly paired contours, changing fill color and a
  growing elliptical spiral. Each contour uses 64 arc-length samples; native
  original curves remain at the endpoint frames. This output was produced on LIME,
  not by a Work-local renderer or a pre-rendered movie.
- The same live runner generated a 17-sample Y effect and outgoing/incoming
  17-sample smooth opacity curves in the effect/transition domains.
- All calls were authoring queries; the project remained at revision 1.

## Gap found and correction

0.1.4 exposed only SetTextComposition for existing assets. With no KineticText
asset in this project, AI could generate geometry but could not register its first
text asset for preview/export. Do not describe those end-to-end steps as passed.

ADR 0035 adds native RegisterKineticText and exposes it through the existing
guarded edit_batch, keeping generic RegisterMedia forbidden. It accepts no file
path and runs no saved source. CLI 0.1.5 carries the correction; all tool names
remain unchanged. Its deployment requires refreshing edit_batch's schema using
the matching release catalog. Live registration/preview/export acceptance is
pending that rollout; the successful authoring queries above do not replace it.
