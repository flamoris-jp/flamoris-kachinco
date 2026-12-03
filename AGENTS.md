# AGENTS.md

This file defines repository-wide rules for AI agents and automated development tools operating in `flamoris-jp/flamoris-kachinco`.

The discipline is adapted from `flamoris-jp/flamoris-2D`: explicit Product/Test/History boundaries, small deterministic changes, Command/Transaction mutations, milestone-based CI, and MCP as an adapter rather than a second hidden editor. Kachinco-specific rules below take precedence for this repository.

## 1. Repository purpose and authority

FLAMORIS Kachinco is an AI-native timeline editor and programmable compositor for reproducible video creation.

Its central workflow is:

**Clapper -> Recipe -> Clip**

- **Clapper**: a named, human-authored reference to time and optional canvas geometry/context.
- **Recipe**: a reproducible restricted-Python program describing a generated edit/effect.
- **Clip**: the rendered output placed on the ordinary timeline.

`main` is the reviewed current baseline. Chat output, local experiments, generated code snippets, old issue text, and prototype artifacts are not authority unless explicitly adopted through repository changes.

## 2. Absolute boundary rules

1. Product runtime, Test/Staging, History/Experiments, and current Docs responsibilities remain explicit and dependency-separated.
2. Product runtime must never depend on tests, staging fixtures, private acceptance media, or history-only assets.
3. MCP, UI, scripts, and AI mutate persistent project state through the same Command/Transaction layer. No parallel hidden AI editing path.
4. Persistent identity uses stable IDs. Human-readable names such as `A-1` are lookup labels, not primary identity.
5. Timeline values use one canonical deterministic time model. Do not create separate UI, MCP, subtitle, audio, or renderer clocks.
6. Canvas geometry is stored in documented domain coordinates, never viewport pixels as persistent authority.
7. Preview and final render share the same evaluation semantics. Do not implement final output as viewport/screen capture.
8. Python Recipes never receive unrestricted OS authority. No arbitrary filesystem, subprocess, shell, environment, or network access.
9. Random behavior is deterministic when reproducibility matters. Require explicit/recorded seeds.
10. Generated output retains provenance sufficient for regeneration.
11. AI-generated source code is not trusted input. Validate before execution/render.
12. Do not duplicate media models, timeline models, render evaluators, subtitle models, or command paths merely for AI/MCP convenience.
13. When a requirement is ambiguous, document the uncertainty or propose an ADR. Do not silently invent authority.

## 3. Suggested repository boundaries

Until an accepted ADR changes them:

```text
product/      current editor/runtime implementation and deterministic local unit tests
test/         integration/system tests outside Product runtime
staging/      manual/visual acceptance setup and non-production fixtures
history/      superseded experiments/prototypes/migration notes
docs/         current design, ADRs, architecture reviews and project plan
```

If the implementation language/toolchain later makes a different physical layout more appropriate, preserve the same dependency direction even if folder names change.

## 4. Core domain invariants

### 4.1 Clapper

A Clapper is a persistent domain object, not a transient selection overlay.

It should have:

- stable ID
- human-readable name
- timeline range
- optional point/rectangle/polygon/path geometry
- optional target-track/layer preference
- optional source clip references
- optional notes/intent

Rules:

- names may be duplicated only if lookup behavior is explicit; prefer uniqueness within an appropriate scope;
- geometry must be defined in domain/project coordinates;
- changing/deleting referenced clips must not silently corrupt a Clapper;
- AI resolves a name to a stable ID before mutating dependent state.

### 4.2 Recipe

A Recipe is reproducible authoring state.

It must capture or reference:

- normalized source program or equivalent IR
- Kachinco API version
- input asset references
- Clapper references
- render/output settings
- deterministic seed(s) when randomness is used
- renderer/version metadata needed by the reproducibility contract

Do not save opaque AI-only state that cannot be inspected, replayed, or migrated.

### 4.3 Clip

A generated Clip is a normal timeline clip plus provenance.

Human editing operations such as move, trim, duplicate, mute, stack, and delete must remain ordinary timeline operations.

Recipe regeneration must be explicit about whether it replaces media in-place, creates a new revision, or inserts a new clip. Never silently destroy hand-edited timing.

## 5. Python / programmable rendering rules

Python is an authoring language, not the rendering engine.

Preferred flow:

```text
Recipe Python
    -> validation / restricted execution
    -> typed Render Commands or IR
    -> deterministic evaluator/renderer
    -> media output
```

Rules:

- expose a small explicit Kachinco API rather than arbitrary third-party imports;
- whitelist capabilities instead of blacklisting dangerous modules;
- enforce CPU/time/memory/output limits;
- deny arbitrary network access;
- deny arbitrary filesystem access; expose explicit asset handles and output targets;
- deny subprocess/shell/process-control access;
- deterministic APIs must not depend on wall-clock time;
- generated code should be previewable/validatable before full render;
- renderer behavior must be testable without running the full editor UI.

## 6. MCP / AI invariant

MCP is an adapter over Product queries/commands, not a second editor.

MCP should expose typed operations for capabilities such as:

- project/timeline/track/clip inspection
- playhead and current selection inspection
- Clapper create/read/update/delete/resolve
- media registration/import
- subtitle/caption operations
- Recipe validation and preview
- render/regenerate
- clip insert/replace/move/trim

Rules:

- query and mutation capabilities are separate;
- mutations use stable IDs and domain coordinates;
- compound AI actions use transactions;
- risky/high-impact operations should support dry-run/preview when useful;
- the editor remains usable without AI/cloud services;
- AI suggestions may be creative, but committed project mutations remain deterministic commands.

Principle: **AI writes intent/programs; deterministic commands commit project state.**

### AI-authored programmable effects (Issues #63–#64)

- Prefer small expressive deterministic primitives and AI composition through MCP
  or restricted Recipes over a growing hard-coded named-effect catalog.
- Do not add a dedicated effect when existing primitives and automation/Recipe
  express it cleanly. Named presets are compositions, never hidden authorities.
- Ordinary property automation uses native typed commands, clip-relative ticks,
  stable point IDs and shared UI/MCP history. Recipe effects retain the existing
  bounded worker, host IR validation, explicit inputs and provenance.
- AI-authored effects must be inspectable and reproducible. UI convenience
  controls must not create a second renderer/evaluator or effect state.
- Linear point sampling is an editing primitive, not an architectural ceiling:
  AI can generate arbitrary sampled motion and bounded Recipe programs.
- ADR 0015 defines still images, conditional v4 visual automation and configurable
  local Effect Library semantics. Library changes never silently rewrite applied
  project state; library path changes never move or delete assets.

## 7. Timeline and media rules

- Keep one canonical timebase and rational FPS model.
- Audio, video, subtitle, generated media, and Clapper ranges must convert through shared time utilities.
- Do not let display frame numbers become the sole persistent time authority.
- Media identity is not a filesystem display path alone; use stable asset IDs with explicit source metadata.
- Re-linking/missing-media behavior must be deliberate and testable.
- Waveform/proxy/cache data is derived state and must not become project authority.
- Generated media output may be cached, but its Recipe/provenance is the durable source for regeneration when promised by the product contract.

## 8. Subtitle/caption rules

Subtitle import/export (including SRT) and styled timeline captions should share a canonical caption domain model where practical.

Do not make SRT text files the internal source of truth for editing.

Caption generation or alignment performed by AI must result in ordinary inspectable caption entries with deterministic time ranges.

## 9. Development order

Unless an accepted ADR changes it:

1. Confirm the current requirement and affected domain boundary.
2. Update design/ADR first when changing persistent data, time semantics, coordinate systems, renderer/Recipe contracts, sandbox capabilities, MCP contracts, or project-file compatibility.
3. Implement the smallest vertical Product change.
4. Add/run the smallest deterministic local tests for changed behavior.
5. Add integration/staging tests only when those environments are actually required.
6. Add CI only when there is a stable behavior/boundary worth protecting.
7. Review through a PR before merging meaningful capabilities to `main`.

Prefer a usable end-to-end slice over broad framework construction.

## 10. Change discipline

- Prefer small understandable changes over architecture pageantry.
- Do not add abstractions, state machines, services, validators, schemas, caches, or workflows unless a product requirement justifies them.
- Keep development-process metadata out of Product project files.
- UI features are incomplete until persistence, Undo/Redo, validation, time/coordinate semantics, and MCP/command implications are considered where applicable.
- Never silently discard Clappers, Recipes, captions, timeline edits, or provenance during migration/reload.
- A generated effect that looks correct once but cannot be reproduced does not satisfy the core Kachinco contract.

## 11. Testing policy

During active implementation:

- run the smallest checks relevant to changed code;
- prefer deterministic unit tests for time conversion, timeline edits, Clapper geometry, serialization, Recipe validation, render-command generation, seeded randomness, command transactions, Undo/Redo, subtitle timing, and migrations;
- avoid premature broad browser/GPU/system harnesses.

At milestones:

- define which stable risks must not regress;
- add the smallest regression suite for those risks;
- use integration tests for cross-module behavior;
- use staging/manual visual acceptance for actual codec/GPU/visual/export risks that deterministic unit tests cannot cover.

## 12. CI policy

- CI protects stable behavior; it does not orchestrate development.
- Prefer one check per distinct risk over overlapping gates.
- Keep expensive codec/GPU/visual/end-to-end checks manual or explicitly triggered until automation has clear value.
- Do not duplicate identical validation on PR and `main` without a distinct post-merge risk.

## 13. GitHub workflow

```text
main          reviewed current baseline
feature/*     implementation work
docs/*        design/research/ADR work
prototype/*   disposable or preserved experiments, not Product authority
integration/* temporary reconciliation work
```

For meaningful capabilities:

1. Issue or documented acceptance criteria.
2. Feature/docs branch.
3. Small purpose-driven commits.
4. Relevant local tests.
5. PR review.
6. Merge only when acceptance criteria and required checks pass.
7. Tag meaningful milestones when useful.

Never leave the latest working implementation only in chat, Downloads, or a local folder.

## 14. Initial design authority

At repository inception:

- `README.md` defines product intent and core concepts.
- `docs/project-plan.md` defines the initial phased implementation plan.
- accepted ADRs under `docs/decisions/` will become authority for durable architectural decisions.

As the project grows, add a `docs/README.md` index and explicit architecture documents rather than allowing design knowledge to fragment across issues and chat.

## 15. Implemented foundation authority (Issue #1)

- `docs/production-architecture.md` defines the implemented architecture; `docs/roadmap.md` is the active delivery order. The older project plan is the long-term vision.
- Use .NET 10, WPF only in `product/Kachinco.App`, and headless Core/Infrastructure. Physical boundaries follow section 3.
- Canonical time is 35,280,000 ticks/second. Use `TimelineTime` for all conversions, reduced rational FPS, and half-open ranges. Never copy 2D's timebase into this product.
- All editing goes through `EditorSession.Execute(EditBatch)`; `ReplaceProject` is explicit Open/New lifecycle, not an editing shortcut. Use immutable snapshots and explicit expected revisions for concurrent clients.
- Native project codec owns frozen v1/v2 input migration and conditional v2/v3/v4 output (ADRs 0014–0015). Image assets or visual automation write v4; otherwise volume curves write v3 and projects without curves retain byte-compatible v2. Core records are immutable wire/query projections. Required fields, decimal-string ticks, version dispatch and unknown-field rejection remain compatibility contracts; changes require a schema decision and regression tests.
- Preview, audio planning and export share `TimelineEvaluator`; encoding never interprets clip placement. `FfmpegEncodingBackend` now encodes rendered RGBA/PCM; it must never evaluate clip placement itself.
- Issue #5 adds the bounded production slice documented in ADRs 0002–0004 and `staging/windows-production.md`; do not infer unrestricted Python, real-time preview or external integrations.
- Run `dotnet test test/Kachinco.Tests/Kachinco.Tests.csproj -c Release` for headless changes; build `Kachinco.slnx` on Windows for shell changes. CI separates Linux contracts from Windows build/startup and runs once on non-main branch pushes.
- Use `staging/windows-foundation.md` for human interaction/layout acceptance; an automated startup smoke is not visual QA.

## 16. Phase 1 media/timeline authority (Issue #3)

- WPF imports through Infrastructure `IMediaProbe`; never construct ffprobe/FFmpeg arguments or parse probe JSON in UI code.
- Probe/validate before `RegisterMedia` or `RelinkMedia`. Relink preserves `mediaAssetId`, clip IDs and timeline placement; missing files are warnings and never prevent project load.
- `TimelineViewport`, `TimelineSnapping` and `TimelineEditPlanner` are transient authoring projections over `TimelineTime`, not a second timeline model.
- Pointer gestures may preview in pixels, but commit exactly one typed move/trim/split command from the original committed range. Never accumulate per-event pixel deltas into Project state.
- Track labels V1/A1/S1 are presentation only. Address tracks and clips by stable ID.
- Selection, playhead/edit cursor, scroll, zoom, snap toggle, hover and drag state remain non-persistent.
- Playback uses the shared evaluator/compositor and bounded PCM/frame windows (Issue #9). Windows consumed audio sample frames supply the clock; UI redraws never advance time. Follow `docs/issue-9-interactive-preview.md` for latest-wins scrub, quality, dependency caches and localized invalidation. Never restore whole-sequence export as ordinary Play.
- Run the Phase 1 headless media/relink/authoring tests, Windows build and startup smoke. Record physical Windows visual acceptance separately in `staging/windows-phase1.md`.

## 17. Production slice authority (Issue #5)

- Follow ADRs 0002–0004 and 0014. Frozen v1/v2 remain input migration contracts;
  volume automation selects v3 output unless Image/visual automation requires v4. Required authoring/provenance fields must not be dropped.
- Recipe source is parsed in the bounded worker and never executed with eval/exec.
  Preserve Windows job limits, POSIX limits, wall timeout and host IR revalidation.
- Recipe generation prepares ordinary commands against one expected revision.
  Regeneration preserves asset/clip identities and never silently destroys manual timing.
- The MCP bridge has no project/session of its own. The same-user named pipe dispatches
  to the UI's session; mutation tools require expectedRevision and share history.
- Run headless contracts including generated MOV/MP4 fixtures. Windows CI builds the
  solution, checks worker enforcement and repeatable raster pixels, and publishes the
  portable bundle. Physical Windows interaction remains `staging/windows-production.md`.
- Phase 9 external integrations and performance work remain needs-driven; do not mark
  them delivered merely because portable packaging exists.


## Shared FLAMORIS repository policy

Organization-wide repository, licensing, security, contribution, and public-release principles are defined in:

- `flamoris-jp/flamoris-commons/docs/repository-policy.md`
- `flamoris-jp/flamoris-commons/AGENTS.md`

This repository-specific `AGENTS.md` remains authoritative for product/domain rules. Where the shared policy and repository-specific rules differ, preserve the more specific product rule unless an explicit FLAMORIS-wide policy change says otherwise.

## Native editor, evaluation and playback authority (Issues #31–#36)

- ADRs 0007–0011 define the completed C++ cutover. One native EditorSession owns
  mutation/validation, project codec, revisions and bounded history. C# EditorSession
  is the shared UI/MCP facade over that handle, never a candidate mutation engine.
- TimelineTime delegates canonical rational frame/sample conversions and reduced
  FPS validation to native. Managed decimal input/display and UI geometry remain
  projections; never restore a parallel BigInteger frame/sample authority.
- Native owns immutable timeline evaluation, shared RGBA composition/PCM mix,
  consumed-sample playback policy, latest-wins generations and bounded decoder
  selection. Managed async device/codec hosts and WPF caption rasterization are adapters.
- Never restore a managed production evaluator/compositor fallback. Frozen managed
  implementations under test are conformance oracles only.
- Pause freezes the physical device first, cancels/joins old work and renders the
  frozen position. Resume primes a bounded fresh queue; end displays the final frame.
- Core references the BCL-only Native adapter. Evaluation snapshots are immutable
  derived views of the native editor, never a second editing/session authority.
  ProjectFileStore retains bounded filesystem I/O; schema conversion is native.
- Frozen managed implementations live only under test. WPF bitmap object caches
  are presentation ownership; decoded frame/audio caches are native.
- Run native sanitizer contracts, managed conformance, real-codec/export, Windows
  raster/package and shared MCP gates. Keep physical A/V acceptance explicit.

## Clip volume and monitoring authority (Issue #30)

- ADR 0014 defines clip-relative signed ticks, clip-scoped point IDs, linear envelope
  multipliers, checked trim/split preservation and conditional v3 persistence.
- Explicit native add/update/delete point commands share UI/MCP history. Constant
  `SetClipProperties` gain/mute edits preserve points.
- Native owns instant and sample-accurate gain evaluation for preview/export. Cache
  keys include full curves; never apply a block-start gain to a changing whole block.
- Monitoring gain is a bounded atomic editor preference outside project/history/export.
  Windows applies it to the output handle, including queued sound, without resetting
  the consumed-sample clock. New outputs inherit the current preference.

## GPU preview authority (Issue #67)

- ADR 0016 defines optional native D3D11 composition over the existing evaluated
  layers. Preserve CPU/export reference semantics, canonical time and consumed
  audio clock. Backend preference is transient editor state, not project state.
- GPU pools have explicit payload budgets. Decoder surfaces, retained recovery
  inputs, cache and presentation buffers are separate memory owners. Do not infer
  total VRAM from the compositor metric.
- The current executable FFmpeg/WPF array contract includes CPU transfers. Do not
  describe it as zero-copy or GPU-resident end to end. Hardware decode is confirmed
  only after the strict hardware-frame download returns a complete valid frame.
- Device/format/allocation failure preserves native CPU recovery. Cancellation
  never publishes partial output or silently disables a healthy decoder. Reset
  joins old work and preserves sticky hardware failure until explicit reselection.
- Run native WARP parity/lifetime and managed adapter/codec/selection tests on
  Windows. Physical performance and 6 GB acceptance are measured separately using
  staging/windows-issue67.md; never substitute WARP speed for GPU speed.

## Clip speed and download authority (Issues #78–#79)

- ADR 0019 adds native SetClipSpeed at 1/2/4/8 with exact source duration,
  conditional v5, shared evaluator/source mapping and PCM sample decimation.
  Legacy v1–v4 retain 1x semantics and conditional v2/v3/v4 encoding.
- Never implement speed as a managed/FFmpeg timeline or change unrelated tracks.
  Timeline duration rounds upward; signed key scaling truncates toward zero;
  overflow/collisions and overlapping speed extensions fail atomically.
- Clip downloads isolate a derived snapshot and use shared rendering/encoding.
  Only generated opaque IDs address temporary bytes. ReadOnly/Edit, document,
  revision and source checks apply to every result; revocation cancels/cleans.
  Hub forwards bounded chunks and pins the actual producer descriptor.
- Required native capabilities are now 32767. Run speed, download, persistence,
  native and real-codec tests; Windows/Hub physical acceptance remains separate.

## GPU export authority (Issue #82)

- ADR 0020 supersedes ADR 0016's preview-only restriction: export owns an independent
  bounded composition backend through ExportFrameRenderer and SharedFrameRenderer.
  Native evaluation, pixel rules, exact same-frame CPU recovery and canonical time
  remain unchanged. No project schema, hidden edit path or zero-copy claim.
- Auto/CPU/NVENC encoding is independent of Auto/CPU/D3D11 composition. NVENC is
  accepted only after a real bounded initialization encode on the selected FFmpeg
  GPU index. A failed hardware video retries once from frame zero through libx264;
  media sources must be replayable. Cancellation/renderer/audio/mux errors do not
  trigger a video retry. Publish only complete files, join processes before cleanup.
- UI and MCP clip-download paths use the same default Auto policy; current main
  has no full-sequence MCP export tool. Preferences remain transient outside project.
- Use staging/windows-issue82.md for four-way times, quality and physical 6 GB VRAM
  acceptance; actual backend/fallback diagnostics are authoritative, not requested
  mode. CQ 19 and CRF 18 are separate policies, not equal-quality guarantees.

## Creation workflow authority (Issues #84–#91)

- ADR 0021 defines native media unregistration, title image/slot commands,
  opacity-curve crossfades and conditional v6. Keep v1–v5 input migration and
  conditional v2–v5 output unchanged when no title metadata is present.
- UI/MCP use the same native commands/history. Captured title PNGs are immutable
  assets retained after commit for Undo/Redo; failed capture cleanup owns only
  its own unpublished file. Never delete original media when unregistering.
- Title slots shift clips/captions/Clappers once in canonical ticks and reject
  destructive release; preview/export retain the existing native renderer.
- Stop retains the consumed-device position; explicit start/step intents update
  playback even when the cursor already equals the requested tick. Paged follow
  is transient presentation state and respects manual gestures.
- Required native capabilities are now 65535. Run CreationWorkflowTests,
  TitleImageTests, sanitizer contracts and Windows CreationWorkflowChecks.
  Physical acceptance remains staging/windows-creation-workflow.md.

## Caption style authority (Issue #95)

- ADR 0022 defines optional caption styles, reference-pixel/normalized coordinates, atomic partial patches, conditional v7 and legacy v1-v6 migration. Native owns style validation/mutation/codec; UI/MCP use the same guarded commands/history.
- Evaluated captions carry styles to the shared WPF raster adapter for preview/capture/export. Null style retains legacy appearance/stacking. Font-only bulk edits preserve all other per-caption fields.
- Required native capabilities are now 131071. Hub descriptors must be updated together with the producer; physical acceptance is staging/windows-caption-styles.md.

## Exported MP4 first-frame replacement authority (Issue #94)

- ADR 0023 defines a file finishing operation, independent of project mutations,
  native timeline evaluation and Undo/Redo. Replace frame zero; never insert or infer a slot.
- Inspect CFR packet timing and a closed IDR boundary. Encode only the opening
  region, copy later H.264 and original AAC, validate timing/audio and strict splice
  decode before publishing a new file. No silent full-video fallback or source overwrite.
- Preview reports the actual encode/copy counts, including all-video encoding when
  no later suitable IDR exists. Never claim losslessness for the re-encoded opening.
- Run Mp4TitleReplacementTests on Linux/Windows. Physical NVENC/Media Player checks
  and normal-timeline performance comparison remain staging/windows-issue94.md.

## Audio/video storage policy

Do not commit audio or video files (including MP3, MP4, WAV, FLAC, M4A, OGG, MOV, WebM and equivalents), regardless of size, ownership, license, or whether they are generated demos or test samples. This also prohibits Git LFS pointers, renamed/encoded media and media hidden inside archives. Do not bypass the rule with `git add -f` or ignore exceptions.

Store media outside Git in approved artifact/media storage. Commit references, SHA-256 digests, provenance, analysis results, scripts and small text/symbolic fixtures instead. Generate temporary synthetic media during tests when needed. Licensing review does not waive this storage policy. MIDI/project data and images retain their existing repository-specific rules.

The `.gitignore` covers common audio/video extensions case-insensitively. Where installed, the `Media policy / No tracked audio or video` PR check also detects force-added files and LFS pointers by filename; it is not a content/archives scanner or a server-side push restriction. Do not rewrite history or remove external assets as part of this rule. See the [shared policy](https://github.com/flamoris-jp/flamoris-commons/blob/main/docs/repository-policy.md#121-audio-and-video-storage).

## Timed editing notes authority

- ADR 0032 adds TrackKind.EditNote, caption-shaped entries and conditional v9. Native owns validation/history/codec/activity; UI and MCP reuse the existing guarded caption commands.
- EvaluatedFrame.EditNotes is an authoring projection only. Never include it in Captions or media pixels. Video, title/MCP capture and project-level SRT export exclude notes. Keep subtitle list/style scopes separate.
- Required native capabilities are 1179647. Keep producer and Hub edit_batch AddTrack enum descriptors aligned. Existing projects without notes retain conditional v2–v8 encoding.
- Run EditNoteTests, native editor contracts and Windows note/drag smoke; physical interaction is separate.

## Scripted Kinetai outline authority (development candidate)

- ADR 0033 adds nested program v3 (`deform` in em units, axis scale/shear).
  Keep text document v1/v2 and conditional host schema 8 unchanged.
- Restricted Python still compiles AST only; native immutable outlines, shared
  sampler and evaluator supply both Cairo and D2D preview/export. No external
  movie generator or per-frame Python execution substitutes for product behavior.
- Point/motion share frame expression bounds, plus a frame-wide sampled-point
  budget. Identity preserves old pixels; invalid domains/budgets fail visibly.
- Required native capabilities are 3276799. Run compiler/native pixels, sanitizer
  contracts, managed persistence and Windows WARP/build checks. Font topology
  correspondence and physical acceptance remain separate from this point API.

## Shared expressive script authoring (development candidate)

- ADR 0034 permits normal Python authoring only inside the explicit supervised
  WASI mode. AST-only Recipe/kinetic modes retain their existing contracts.
- Kinetai, effects and transitions share one isolated runner. No host exec/eval
  of supplied source, writable preopens, inherited environment/network/credentials
  or automatic native-Python fallback. A subprocess alone is not a sandbox.
- Authoring returns data. Validate it before native commands/publication; retain
  source/inputs/runtime identity for explicit regeneration. Loading never executes.
- Adversarial guest tests and real native/render/export evidence are required.
  Record adapter gaps and physical acceptance separately; do not claim that a
  passing sandbox probe completes the whole editing workflow.

- The shared authoring candidate also exposes native outline snapshots (capability
  4194304); required native capability mask is 15859711, including embedded text registration (8388608). Keep Windows package
  identity and native contract expectations in sync.

- Generic shared-script RGBA packs are data, validated through native RGBA decode
  and materialized as normal Image clips/projects with source/input sidecars.
  Use the same compositor/export; never add a second font/video renderer. Frame
  publication uses a new staging folder and rejects malformed/oversized data
  before encoding. Streaming and existing-clip media replacement are separate.

## Frame-evaluated warp authority (Issue #138, CPU development)

- ADR 0036 defines optional Clip.FrameWarp, native SetClipFrameWarp, source-tick
  motion and conditional schema 10. Legacy no-warp files retain v2–v9 output.
- Image/map references use registered Image IDs, native validation and media-in-use
  checks. Unknown fields/non-finite parameters fail. Original dimension mismatch
  and missing files fail explicitly at the decoder boundary.
- Native CPU warp runs before ordinary composition in SharedFrameRenderer. Keep
  exact zero/mask identity, premultiplied bilinear sampling, edge clamp, canonical
  source time and shared preview/export. No per-frame Python or second renderer.
- Preview/window/download dependencies include all depth/mask inputs and stamps.
  Do not retain whole-shot RGBA; metadata and existing decoder caches stay bounded.
- Required native capabilities are now 32636927. Refresh producer and deployed Hub
  edit_batch schema together. Run FrameWarpTests, native sanitizer contracts and
  the manual CLI full-HD shot. Physical artwork/LIME/Windows and GPU acceptance
  remain separate from synthetic/local CI evidence.

## GPU frame-warp authority (Issue #138)

- ADR 0037 adds optional native D3D11/Vulkan compute over ADR 0036 data. No schema
  or time change. Build only repository shaders; never accept user SPIR-V/HLSL.
- CPU is the reference. Preserve exact zero/mask copy, edge clamp, premultiplied
  bilinear sampling and one-byte/channel parity tolerance. Native O(width+height)
  phase tables do not move per-pixel work or timing into Python/FFmpeg.
- Auto admits physical GPUs only, validates a bounded parity probe, and recovers
  the exact same inputs on CPU with sticky diagnostics. GPU mode requires success.
  Cancellation and invalid inputs are never hidden as fallback success.
- Preview, export and capture explicitly own/dispose bounded GPU resources.
  Charge device/upload/readback/table and retained CPU payload; preserve completion
  before resize/free. Report warp evaluations/device/time separately from encoding
  and composition. Software WARP/lavapipe is correctness validation, not GPU speed.
- Required native capabilities are 66191359. Linux needs Vulkan headers/glslang at
  build time and optional loader/Mesa runtime; CPU works without a Vulkan loader.
  Preserve the typed render-node/group setup; no privileged container or /dev/kfd.
- Run FrameWarpGpuTests, native software-compute parity/lifetime and sanitizer
  contracts, CLI mode/diagnostic tests, Windows package/build and Docker acceptance.
  Require a physical GPU observation/render before claiming acceleration.


## Programmable pixel authority (ADR 0038)

- The pixel authoring domain uses the existing supervised WASI runner. Python
  constructs bounded numeric instructions; native validates/executes them. Loading
  never runs source. Never compile supplied shader source or accept SPIR-V/HLSL.
- One trusted pixel_vm.inc defines CPU/GLSL/HLSL instruction math. Preserve budgets,
  canonical source ticks, explicit seed, clamped premultiplied sampling, exact texel
  identity, source/input dependencies and same-frame CPU recovery. New algorithms
  are data, not new named native effects or managed/FFmpeg pixel evaluators.
- Native SetClipPixelProgram shares ordinary commands/history and conditional
  schema 11; no-program projects retain conditional v2–v10. Preview, capture,
  downloads and export share the same renderer and input/reference validation.
- Required native capabilities are 133300223. Refresh author_script's pixel domain
  and edit_batch together in the producer/Hub catalog. All 19 tool names remain.
- Run PixelProgramTests, native sanitizer/program/software-compute parity,
  actual WASI authoring and shared real-codec preview/export tests. Physical program
  execution is required before acceleration claims. Do not claim GPU-resident chains.

## Workspace-staged media authority (Issue #144)

- ADR 0040 scopes background preparation to operator-attested write-once media
  under the active workspace. Files owns transfer/publication/retention; Kachinco
  owns safe native identity, full hash/probe and explicit native registration.
- Preserve ordinary guards, 15-second request limits, single native session and
  shared history. Preparation never edits/saves. Uncertain/consumed jobs never
  replay, including after Undo/restart. No original media copy/move/delete or
  automatic Files ack. Retention and NAS writer guarantees are rollout gates.
- Run WorkspaceMediaImportTests on Linux and Windows, pin the producer/Core
  catalog, and keep physical 10 GiB/shared-folder acceptance separate from CI.
  Do not enable settings, publish a release or refresh a live Hub merely to merge.
