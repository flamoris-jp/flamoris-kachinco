# Shared script authoring validation — 2026-11-29 JST

Development feature on PR #133; no live deployment. The shared runner uses pinned
WASI CPython 3.15.2 and Wasmtime 51.0.0 in a supervised process. It is a capability
sandbox, not an OS namespace/VM or a claim of zero residual risk.

## Evidence

- Native Release build/7 CTest targets passed, including existing geometry and
  scalar-program regressions. Managed integration tests cover the new native
  outline-snapshot API.
- Initial shared integration suite passed 7 tests. Subsequent 9-test suite passed
  with actual file/read/write/network/process/runtime-modification denials,
  allocation/output/cancellation, editable geometry, native effect/transition
  history, frame-pack materialization, replaced runtime inventory and load-only
  behavior. The final 10-test suite also passed, including read-only MCP queries, busy-job
  admission and actual fuel exhaustion after the guest entered an infinite loop.
- Full local managed regression at the first shared milestone: 419 passed,
  2 failed, 1 skipped / 422. Both failures are unchanged named-pipe envelope tests
  denied Unix socket creation by the Work execution environment. Final Linux CI
  on `a609dff8` passed: 423 passed, 0 failed, 1 skipped / 424, plus native sanitizer
  contracts and real-media export smoke.
- Final Windows CI on `a609dff8` passed: 126 passed, 0 failed, 18 skipped / 144
  in the managed/native selection (including the shared runner), plus 8 passed
  Glyph/WARP tests. Portable publication, archive integrity, external MCP smoke
  and packaged editor/companion launches all passed. Packaging verifies the pinned runtime
  inventory and allows exactly its declared entries plus the two known bootstrap
  files; undeclared source and all links remain rejected.
- Product [run 46219129646](https://github.com/flamoris-jp/flamoris-kachinco/actions/runs/46219129646)
  and Linux Updater candidate [run 46219135356](https://github.com/flamoris-jp/flamoris-kachinco/actions/runs/46219135356)
  succeeded on the implementation commit. Candidate install/start, container export
  and Hub namespace checks passed; the live publish job was skipped.

## Native media demonstrations

All media remains outside Git, with exact source/input/result documents and host
projects retained. Source snapshots came from the native text/preview pipeline.

- Gothic/Mincho 「あ」: source/target contours from actual Noto Sans/Serif CJK JP,
  explicit contour pairs (0->1,1->0,2->2), equal-arclength interpolation, original
  cubic endpoint shapes, changing color and elliptical movement. WASI script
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

Windows/Linux packaging checks and small MCP query regressions passed as recorded
above. A common graphical source-editor panel, full-song image streaming,
automatic replacement of existing media clips, live Hub descriptor/deployment
and physical Mango/LIME GPU acceptance remain separate. These do not substitute
for the implemented CLI/registered producer APIs and bounded native data path.

## Final generated artifacts

All three final media files were regenerated using implementation commit
`a609dff8ef24883b4a241b59590788f7da1e3901`, then ffprobe-checked and visually
inspected. The project archive retains exact source/input/result documents,
native projects, PNG frame assets and the Noto font license.

- Shared_Script_Font_Morph_Final.mp4: 4.000 s, 120 frames / 30 fps, 1920x1080,
  SHA-256 `68b138639c2c9bf2cad2cabd5a713d45da6386c4d931d289c6d99442aaf49284`.
- Shared_Script_Pixel_Wipe_Final.mp4: 1.0625 s, 17 frames / 16 fps,
  SHA-256 `0ce298759371db923778173e936da072828b53c7d7b8f29ca191bbd12d29e3b8`.
- Shared_Script_Pixel_Effect_Final.mp4: 1.0625 s, 17 frames / 16 fps,
  SHA-256 `e04d6d354d994a99d2356b8047157a169239bb5edc5a495f28237f93a16f501a`.
- Shared_Script_Proof_Projects.zip: SHA-256
  `3b3de12766a96df14b60cfd4f834e87fd2531a1e9f67ae355f9eff6ba5562f37`.

The main morph example follows an elliptical orbit; the earlier v3 Glyph proof
used a growing-radius spiral. Both are authored motion, and arbitrary trajectories
can be expressed by the common Python entry. No automatic font pairing is claimed.

Current MCP queries return inline JSON; large-result/chunked-apply transport is
not implemented. Use CLI for the included full geometry/pixel documents. No claim
of full large-document live Hub acceptance is made by producer registration.
