# Kinetai scripted outlines — implementation evidence

Date: 2026-11-29 JST. Candidate implementation: PR #133, commit
`d2dfd49f41827fab0bc50546306af28a4ee5ee43`, based on main
`1133f0796b736ddc9bde84d0499bc75593d9b5cb`. Not released or deployed.

## Local Linux

- GNU 14.2 / C++17 Release native build: passed with warnings as errors.
- All 7 CTest targets passed. Compiler contracts include actual ordinary-font
  and Glyph outline pixels, identity, axis transforms, time seeking, invalid
  coordinates/domains/IR and frame-wide point bounds. Native C++ contracts also
  exercise v3 directly, including in the sanitizer build.
- ASan/UBSan: all 7 targets passed with `ASAN_OPTIONS=detect_leaks=0`.
  LeakSanitizer cannot operate under this workspace's ptrace constraints. This
  local result does not claim a successful leak scan; CI retains leak detection.
- Full managed suite: 411 passed, 2 failed, 1 skipped / 414 total. Both failures
  were unchanged McpEnvelopeTests named-pipe clients rejected by this execution
  environment (`SocketException: Permission denied`). No product changes were
  made to bypass that restriction.
- Focused KineticTests + GlyphTests: all 20 passed, including v3 source/IR,
  host persistence, Undo/Redo and reopen. Existing v2 preservation also passed.

## Native CLI demonstration

An 8-second saved composition contains ordinary Noto Sans CJK JP outlines for
「あいうえお」 followed by three imported Glyph units for 「赤い靴」. The Glyph source
is the repository's `test/Kachinco.Tests/Fixtures/glyph-demo/manifest.json`, imported
through the normal `kinetai import-glyph` command. It is an existing original
Apache-2.0 authored-skeleton fixture, not newly generated Glyph output.

The saved `deform` twists and waves local points; `animate` varies axis stretch
and places the Glyph units on a growing spiral. A light native stroke makes the
original dark Glyph fill visible on the black host background. The exact script,
`.ktproj`, embedded `.fkproj`, README and export log are retained in the companion
project archive outside Git. No external Python text/movie renderer was used.

Pipeline: `kinetai script` -> `kinetai frame` -> `kinetai add` -> ordinary
`kachinco export --encoder cpu`. Pango/Cairo rendered the text, the shared native
host compositor rendered all 240 frames on CPU, and libx264 encoded the video.
Export reported 13,106.7942 ms total, 10,255.0091 ms video render time. These are
single-run workspace observations, not a production/MV/GPU benchmark.

ffprobe confirmed H.264, 1920x1080, 30/1 fps, 240 frames and 8.000000 seconds.
The host supplied a silent AAC track. Decoded frames were visually inspected.

- `Kinetai_Script_Demo.mp4`: SHA-256
  `f7bb9539a8b4b40215da84ecdb09af78d81a92dd3164b99170fff854b7e34a41`
- `Kinetai_Script_Demo_Project.zip`: SHA-256
  `e613680c98cc0802684bb6fabb5ada7a773b8d75c75df619d634f02cd10eab96`

## Cross-platform gate

[Product run 46213418840](https://github.com/flamoris-jp/flamoris-kachinco/actions/runs/46213418840)
checked the implementation commit. The Linux job completed successfully:
all 7 sanitizer targets passed with normal leak detection, the full managed
suite passed (413 passed, 1 skipped), and the real-media CLI export smoke passed.

Windows native/solution build, managed-native parity, bounded-worker/raster and
Glyph persistence/WARP checks have passed. Portable packaging and launch checks
found a stale `required-capabilities` entry in `BUILD-INFO.txt`. The packager
was corrected to 3276799, matching the native adapter and package acceptance
contract. The final rerun result is recorded on PR #133. Physical Mango/LIME
device acceptance remains separate.
Automatic contour correspondence between different fonts is outside this slice.

## Final package/candidate results

Commit `1e07fcd40fc1e640a214c5bd14f0895e212a4ac7` fixes the Windows package
identity only; renderer/compiler code remains the implementation above.
[Candidate run 46213897325](https://github.com/flamoris-jp/flamoris-kachinco/actions/runs/46213897325)
completed successfully: Linux and Windows Product jobs, portable editor/bridge
MCP acceptance, KineticTypo launch, image/catalog build, actual Updater/container
smoke and Hub namespace verification all passed. Publishing was skipped on this
feature branch. No live installation/deployment occurred.

The same commit's independent Product run 46213891732 had one failure in the
unchanged `MediaUploadTests.RevocationDuringProbeAndOldPreparedReservationCannotImport`
(cleanup file count 1 instead of 0). The same test passed in the candidate run
and in the earlier full Linux run. This is recorded as an intermittent existing
upload cleanup concern, not silently weakened or fixed by unrelated text work.
The complete passing candidate run establishes the feature/package checks;
physical GPU acceptance and automatic font correspondence remain outside them.
