# Kachinco Linux CLI 0.1.11

Adds optional operator-owned `importRelativePrefix` to restrict staged-media
registration to a protected publication domain inside the active `media/`.
Other names are rejected before receipts/hash/probe work or project mutations.
Matching is ordinal and component-bounded. CLI and local Windows configuration
reuse the same store check; paths remain normal project-relative `media/...`.

Use this setting for a mixed editable workspace whose new material is published
through a verified Files managed write-once prefix. The setting does not harden
files, enable Files, change a mount, or infer retention from a successful transfer.
Confirm actual server protections and publisher/consumer principals before opt-in;
keep cleanup disabled. Existing whole-directory write-once configurations remain
compatible when the optional scope is absent.

Public MCP tool names/input schemas, project codec, upload bounds, native history
and consumed/unknown receipt semantics are unchanged. Updater settings and existing
workspace configuration remain retained; update-time opt-in is not automatic.
Physical 10 GiB/CIFS/codec acceptance remains separate. Compatible from 0.1.10.

## Included CLI 0.1.10 changes

Includes the staged-media registration implementation from #146 and the subsequent
reviewed main baseline through #149 (1b4b77c0f4bbe7346254a14d5e1f0654e06cec6a).
This release is built from that combined source; it does not reuse the older
0.1.9 image or a pre-fix #146 candidate.

Four Edit-only guarded media_import_begin/status/finish/cancel tools verify and
register existing image/video/audio files under the active workspace media
directory without retransferring, copying, moving or deleting the payload.
Maximum file size is 10 GiB. Preparation hashes/probes asynchronously; explicit
finish uses fresh guards, ordinary native RegisterMedia and shared Undo/Redo.
Durable receipts preserve consumed IDs and unknown-outcome recovery, so retries
never resurrect a registration undone by the user. Project schema and the
existing 512 MiB upload limits are unchanged.

Refresh only this producer's Hub catalog with the four reviewed import schemas
after update, retaining its other tools, identity, settings and credentials.
The CLI catalog grows from 19 to 23 tools. Operator opt-in is still required:
sourcePolicy=writeOnce and a separate durable local importJournalRoot in
workspace.json. Verify Files publication/retention and server-side writer controls
before opting in; a successful transfer or read-only client mount alone is not
that guarantee. Keep automatic deletion disabled. Registration, project save,
application use and Files receipt acknowledgement are separate steps.
See the repository's docs/workspace-media-import.md and ADR 0040 for configuration,
bounds, cancellation, recovery and actual-use acknowledgement.

The combined source baseline also contains #149's track drag reorder and bounded
trim/snap preview corrections, accessibility, gesture cleanup and short-clip hit
testing fixes. Those WPF interactions require the corresponding Windows build;
installing this Linux CLI release does not update a running Windows desktop.
Their shared Core behavior and Windows regressions remain in the paired CI gates.

The Updater recipe keeps the existing seven settings keys and original mount,
GPU/render-node and credential contract. Updating retains workspace configuration,
projects, media and exports. This release does not auto-enable import policy or
move existing media. Current 0.1.9 installations are explicitly compatible.
Physical 10 GiB/NAS/source-retention acceptance is separate from software CI.

## Included CLI 0.1.9 changes

Fixes project inspection replies that exceeded the desktop/Hub transport budget.
The existing read-only `get_project` now supports bounded `summary`, `assets`,
`sequences`, `tracks`, `clips` and `captions` views with offset/limit pagination.
Pin the returned revision across pages to detect concurrent edits.

Empty input retains the small full-project response shape. Full snapshots are
limited to 512 KiB; oversized snapshots return `project_snapshot_too_large`
with guidance to use the bounded views. Metadata pages are limited to 256 KiB,
default to 32 items and allow at most 64. Embedded programs and geometry remain
in native project state; metadata pages report their presence instead of copying
the full payload. Queries do not save projects or change revision/history.

Refresh only the existing deployed producer's `get_project` Hub catalog schema,
then refresh client tool discovery. All 19 tool names remain. Existing Updater
settings, projects, media, exports, mount guards and rendering policy are retained.
This release does not add registration of files staged by Files/Dropbox; that
remains a separate feature (Issue #144).

## Included CLI 0.1.8 changes

Adds frame-evaluated programmable pixels: Python in the existing WASI authoring
runner constructs bounded numeric programs over UV/source time, registered image
samples, arithmetic and explicit seeded noise. Native CPU, Vulkan and D3D11 execute
one trusted shared instruction set; waves, finite-tap blur and procedural fog need
no effect-specific native code. Opening saved programs never runs Python.

Use author_script domain pixel and the guarded SetClipPixelProgram command, or
CLI script run/apply. Programs use conditional schema 11; update every reader
before opening these files. No-program documents retain v2–v10 output. Program
inputs share media guards, cache/download dependencies and native history. Preview,
capture and export use the same renderer; Auto recovers the same input on CPU.
Composition.PixelProgram reports actual device/evaluations/time separately.

All 19 tool names remain. Update the Hub catalogs for author_script's pixel domain
and edit_batch's new command together. Updater settings remain the 0.1.5 keys,
with default auto compute; no new update-time setting is required. See
pixel-program.md for limits and numeric semantics. GPU-resident chaining is not
claimed; physical program execution/performance is separate acceptance.

## Included CLI 0.1.7 changes

Adds frame-evaluated depth/masked Image warp with native CPU and optional Vulkan GPU evaluation (Issue #138), guarded MCP commands and conditional schema 10. The Windows package uses D3D11 for the same warp contract. Static inputs are retained on-device; Auto falls back to CPU for the same frame on GPU failure.

Use `--warp-backend auto|cpu|gpu` independently of CPU/VAAPI encoding. `gpu warp-check` executes a bounded physical-device parity probe; software devices are never counted as GPU use. Export metrics report warp device/evaluations/readback-inclusive times separately from composition/encoding. The runtime image includes the Vulkan loader and Mesa drivers, retaining the existing DRM render-node/group configuration. GPU acceleration still requires compatible device/driver access and physical acceptance.

The Updater recipe retains the 0.1.5 settings keys and uses the entrypoint default auto. Version 0.1.6 introduced a new template variable that existing installations could not resolve during configuration generation; 0.1.7 removes that migration requirement. CLI `--warp-backend gpu` still requires a successful startup probe. Existing settings, projects/media/exports and NAS mount guards remain. Existing no-warp projects retain their v2–v9 encoding. Refresh the producer/Hub edit_batch schema to expose SetClipFrameWarp, preserving identities and credentials.

## Included CLI 0.1.5 changes

Closes the AI-only creation gap found during live 0.1.4 acceptance. The existing
guarded `edit_batch` now accepts `RegisterKineticText(mediaAssetId,name,textComposition)`.
Native code validates embedded geometry, derives its duration and chooses its
internal `.ktproj` identity. No file path or generic media-registration grant is
accepted. It can share one transaction with CreateSequence/AddTrack/InsertClip,
followed by ordinary preview/export and Undo/Redo. Existing compositions still
use SetTextComposition. All 19 tool names remain unchanged; refresh edit_batch's
schema from this release's cli-tools.json in the deployed Hub catalog.

Adds the shared isolated Python authoring implementation from PR #133. Kinetai, effects and transitions use one supervised WASI CPython/Wasmtime runner. Ordinary collections, loops and helpers can edit explicit native outline or RGBA snapshots. Generated data passes the existing native validators, commands and compositor. Pinned interpreter dependencies and the trusted Python host are included in the Linux image. Opening a saved document never runs source automatically.

CLI supports outline extraction, authoring, guarded property/geometry application, pixel frame-pack materialization and normal project export. New read-only MCP queries are `author_script` and `text_outlines`. Refresh the existing deployed `kachinco-lime` tool catalog from this release's `cli-tools.json`, preserving its identity, endpoint, credential reference and other deployment configuration. An old Hub catalog does not expose new tools merely because the application updated. Current MCP responses are inline; use CLI for large generated documents. A GUI source editor is outside the owner's current requirement.

Includes 0.1.3 timed editing notes from PR #131. Notes share ordinary guarded commands/history and persist in projects, but are excluded from video, frame/title capture and SRT export.

Projects containing editing-note tracks use conditional schema v9, including empty or disabled note tracks. Older applications cannot open v9; update each reader before opening these projects. Projects without note tracks retain their prior conditional v2–v8 format. The updated managed host requires the matching native runtime packaged in this release.

Hub PR #62 provides the matched EditNote enum descriptor. After updating each producer, refresh only edit_batch in its existing deployed Hub catalog, preserving all other tools, namespace, connection settings and credentials. Merging Hub source alone does not refresh a live catalog.

Updater updates from CLI 0.1.0–0.1.5 preserve existing settings, workspace, media, exports and mounts. This release does not relocate data or rewrite projects automatically. Retain the documented workspace.json and NAS mount guards. VAAPI requires typed DRM render-node support in Updater 1.0.15 or a compatible successor; actual hardware performance remains deployment acceptance.

Publication requires product gates and real Docker/Updater CPU install/start/export acceptance. Verify SHA256SUMS and follow the supplied linux-cli.md. Downloading or publishing does not install the service or update the live Hub catalog. Physical Windows interaction, VAAPI hardware and NAS permissions remain separate acceptance.
