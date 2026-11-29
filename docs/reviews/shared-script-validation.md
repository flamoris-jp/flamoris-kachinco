# Shared script authoring validation — 2026-11-29 JST

Development feature on PR #133; no live deployment. The shared runner uses pinned
WASI CPython 3.15.2 and Wasmtime 51.0.0 in a supervised process. It is a capability
sandbox, not an OS namespace/VM or a claim of zero residual risk.

## Evidence

- Native Release build/7 CTest targets passed, including existing geometry and
  scalar-program regressions and the new native outline-snapshot API.
- Initial shared integration suite passed 7 tests. Subsequent 9-test suite passed
  with actual file/read/write/network/process/runtime-modification denials,
  allocation/output/cancellation, editable geometry, native effect/transition
  history, frame-pack materialization, replaced runtime inventory and load-only
  behavior. A final MCP/read-only test and regression pass are being completed.
- Full local managed regression at the first shared milestone: 419 passed,
  2 failed, 1 skipped / 422. Both failures are unchanged named-pipe envelope tests
  denied Unix socket creation by the Work execution environment. Linux CI on
  commit 000ddb54 passed the complete suite and real-media export smoke.
- Windows native/managed shared-script/WARP checks passed on 000ddb54. Portable
  publication identified that trusted runtime Python/bootstrap files needed
  explicit packaging source exceptions. Packaging now verifies the pinned runtime
  inventory and allows exactly its declared entries plus the two known bootstrap
  files; undeclared source and all links remain rejected.

## Native media demonstrations

All media remains outside Git, with exact source/input/result documents and host
projects retained. Source snapshots came from the native text/preview pipeline.

- Gothic/Mincho 「あ」: source/target contours from actual Noto Sans/Serif CJK JP,
  explicit contour pairs (0->1,1->0,2->2), equal-arclength interpolation, original
  cubic endpoint shapes, changing color and circular/spiral movement. WASI script
  -> ordinary Kinetai geometry clips -> normal Kachinco host export. 4 seconds,
  120 H.264 frames, 1920x1080 / 30 fps; native CPU composition / libx264. The
  single export reported 4590.2676 ms total. This is not a production benchmark.
- Curve effect + transition: the same runner creates native Y-motion samples and
  outgoing/incoming opacity samples; CLI applies them to ordinary host clips and
  exports 120 frames. Native Undo/reopen coverage is in integration tests.
- Generic pixel wipe: source images captured by the existing native quarter-size
  preview; the same WASI runner edits RGBA bytearrays with a row-dependent mask.
  The validated result is materialized to PNG Image clips and exported by the
  normal host pipeline. 17 H.264 frames / 16 fps, 1.0625 seconds. No dedicated
  native wipe effect or external movie renderer was added.
- Generic pixel effect: the same runner transforms color channels with ordinary
  Python bytearrays and lookup tables, then uses the same native frame-pack route.
  17 frames / 16 fps. Frame/source documents accompany the generated project.

## Remaining acceptance

Final Windows/Linux packaging checks and MCP query regressions are recorded on
PR #133. A common graphical source-editor panel, full-song image streaming,
automatic replacement of existing media clips, live Hub descriptor/deployment
and physical Mango/LIME GPU acceptance remain separate. These do not substitute
for the implemented CLI/registered producer APIs and bounded native data path.
