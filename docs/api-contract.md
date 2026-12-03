# Shared editing API and live MCP adapter

The managed API is a facade over the sole native EditorSession editing authority
(ADRs 0010–0011). UI and MCP share its commands/revisions/history. The live named-pipe MCP
adapter and stdio bridge are described in [ADR 0005](decisions/0005-mcp-core-migration.md).
Persistent file JSON remains a separate versioned boundary.

Dedicated `media_upload_begin`, `media_upload_write`, `media_upload_finish` and
`media_upload_cancel` tools transfer bounded bytes into host-owned storage.
All require Edit and runtime/document/revision guards; only finish registers an
asset through ordinary `RegisterMedia` and increments shared history. They accept
no source path, URL or media metadata. See [ADR 0018](decisions/0018-mcp-media-upload.md)
for limits, lifetime and uncertain-result recovery. Generic `edit_batch` still
cannot register arbitrary filesystem media.

## Lifecycle, queries and mutations

| Surface | Contract |
| --- | --- |
| `new EditorSession()` | Empty transient editing session; no IO |
| `GetProject()` | Immutable ProjectSnapshot: project, revision, canUndo, canRedo |
| `GetSequence(sequenceId)` | Structured result with sequence or SEQUENCE_NOT_FOUND |
| `TimelineQueries.ListSequences/ListMediaAssets` | Explicit stable order by ordinal UUID |
| `TimelineQueries.ListClips/ListCaptions` | Ordered by startTicks then ordinal UUID; use IDs to address entries |
| `Execute(EditBatch)` | Ordered typed commands, optional expectedRevision, optional dryRun |
| `Undo/Redo(expectedRevision)` | One committed batch, revision increment, structured failure |
| `ReplaceProject(project, expectedRevision)` | Validated Open/New lifecycle; clears history; no filesystem IO |
| `ProjectFileStore.LoadAsync/SaveAsync` | File IO boundary with cancellation and diagnostics |
| `TimelineEvaluator.Create/Evaluate` | Validated immutable source snapshot and half-open frame evaluation |
| `ExportPlanner.Create/EvaluateFrame` | Rational export plan using that same evaluation |

Snapshot project includes every sequence, track, asset, clip, caption, duration,
source range, enabled flag and property. Tracks retain bottom-to-top semantic order.
To make an AI decision atomically, query **one ProjectSnapshot** and use its revision
for all operations; don't pair a stale sequence query with an unrelated revision.

## Commands

- `CreateProject(projectId, name)` — only on an empty session.
- `CreateSequence(sequenceId, name, settings, durationTicks)`.
- `RegisterMedia(asset)` — explicit validated image/video/audio metadata (PNG/JPEG/WebP, MOV/MP4 and WAV/MP3/M4A). Human import first
  obtains it through `IMediaProbe`; Core still has no file/process dependency.
- `RelinkMedia(mediaAssetId, sourcePath, durationTicks, sampleRate, channels)` —
  replaces source metadata for the same logical asset after probe/compatibility
  validation; referenced clip IDs and placements do not change.
- `AddTrack(sequenceId, trackId, name, kind)` — appends above existing tracks.
- `InsertClip(sequenceId, trackId, clip)` — explicit asset ID and source/timeline range.
- `MoveClip(sequenceId, clipId, targetTrackId, startTicks)`.
- `RippleReorderClip(sequenceId, clipId, beforeClipId)` — reorder inside a non-overlapping
  contiguous run on the same track; null means the run end (ADR 0012).
- `TrimClip(sequenceId, clipId, startTicks, sourceInTicks, durationTicks)`.
- `SplitClip(sequenceId, clipId, splitTicks, rightClipId)` — strict interior split.
- `DeleteClip(sequenceId, clipId)`.
- `SetClipProperties(sequenceId, clipId, enabled, appearance, audio)`.
- `AddClipVolumePoint(sequenceId, clipId, point)` and
  `UpdateClipVolumePoint(sequenceId, clipId, point)` use
  `VolumePoint(id, tick, multiplier)`; `DeleteClipVolumePoint(sequenceId, clipId, pointId)`
  removes one point. IDs are clip-scoped, tick is signed clip-relative Int64 and
  multiplier is finite [0,16]. Points interpolate linearly and hold outside endpoints;
  no points means 1. Constant clip gain multiplies the envelope.
- Constant `SetClipProperties` edits preserve existing points. Trim shifts points by
  old-source-in minus new-source-in; split copies/offsets them without dropping keys.
  Native validates ordered unique times and up to 4096 points per clip.
- `SetTrackEnabled(sequenceId, trackId, enabled)`.
- `ReorderTrack(sequenceId, trackId, newIndex)` — zero-based bottom-to-top index.
- `AddCaption(sequenceId, trackId, caption)` / `DeleteCaption(sequenceId, captionId)`.

`TimelineEditPlanner` is the shared Phase 1 gesture/adapter planner for move, trim
and split. `TimelineViewport` converts pixels to canonical ticks with explicit
decimal round-half-away-from-zero behavior. `TimelineSnapping` compares integer
tick distances and resolves equal distances to the lower tick. None is persistent
state, and all resulting edits still execute through `EditorSession.Execute`.

Each command must leave a valid candidate before the next executes. Add referenced
assets/tracks before clips. A failure rolls the whole batch back. An unknown command
fails UNSUPPORTED_COMMAND. Caller-generated IDs make dependent batch operations
unambiguous. Empty/null operations and invalid domain data are rejected.

## Example (headless human or AI adapter)

```csharp
var session = new EditorSession();
var projectId = Guid.NewGuid();
var sequenceId = Guid.NewGuid();
var assetId = Guid.NewGuid();
var trackId = Guid.NewGuid();
var clipId = Guid.NewGuid();
var result = session.Execute(new EditBatch([
    new CreateProject(projectId, "FLAMORIS"),
    new CreateSequence(sequenceId, "MV", SequenceSettings.Landscape,
        8 * TimelineTime.TicksPerSecond),
    new RegisterMedia(new MediaAsset(assetId, "Shot", "shot.mov", MediaKind.Mov,
        8 * TimelineTime.TicksPerSecond)),
    new AddTrack(sequenceId, trackId, "V1", TrackKind.Video),
    new InsertClip(sequenceId, trackId, new Clip(clipId, assetId, 0, 0,
        8 * TimelineTime.TicksPerSecond, true,
        ClipAppearance.Default, AudioProperties.Default))
], ExpectedRevision: 0));
// Check result.Success; inspect result.Diagnostics before saving or proceeding.
// session.Undo() undoes this entire insertion, including project creation.
```

## Wire adapter requirements

Use nonempty UUID strings for IDs and decimal Int64 strings for ticks/revisions,
plus explicit rational FPS integers. Reject unknown operations/fields and preserve
diagnostic code, severity, entityId and path. Do not serialize the abstract command
hierarchy with unsafe CLR type metadata. The live adapter uses an explicit `type` discriminator and a closed C# command
allowlist with strict constructor-field decoding. Reuse Core validation afterwards.

The C# API returns REVISION_CONFLICT for expectedRevision mismatch. MCP Core
rejects stale guards with `error.code: stale_revision`; re-query and re-plan.
Dry-run runs the same validators and returns diagnostics without committing or
reserving IDs. It does not guarantee a later commit if another caller edits.
There is no durable request deduplication yet. After an uncertain response, query
the explicit IDs/revision before retrying.

A future separately authorized MCP export route would use `IExportService` and transient job IDs/status. The
FFmpeg encoding boundary receives already rendered/mixed media; no effect, clip,
caption or time semantics may be recreated in an MCP tool or FFmpeg command string.

## Production commands and tools

- `SetSequenceDuration(sequenceId, durationTicks)` rejects shrinking through existing items.
- `TimelineEditPlanner.Place` produces full-duration insertion plus any necessary
  explicit duration extension as one revision-checked batch.
- `UpdateCaption(sequenceId, captionId, startTicks, durationTicks, text, enabled)`.
- `AddClapper/UpdateClapper(sequenceId, clapper)`; `DeleteClapper(sequenceId, clapperId)`.
- `AddRecipe/UpdateRecipe(sequenceId, recipe)`; updates advance revision by one.
- `SetGeneratedProvenance(mediaAssetId, provenance)` is used with generated-media replacement.
- `ClapperQueries.Resolve(project, sequenceId, name)` uses sequence-local unique ordinal names.

MCP tools: `get_project`, `edit_batch`, `undo`, `redo`, `clapper_resolve`,
`recipe_validate`. Read only exposes inspection, Clapper resolution and bounded Recipe
validation; Edit additionally exposes batch and shared history.
Tool schemas describe arguments; batch command fields match camelCase C# constructor
names. Int64 values are decimal strings, IDs are UUIDs, enums are exact names.
`get_project` includes the v2/v3/v4 envelope and transient visible sequence/clip/playhead.

Example command within `edit_batch.commands`:

```json
{"type":"SetSequenceDuration","sequenceId":"00000000-0000-0000-0000-000000000002","durationTicks":"352800000"}
```

UI Recipe generation first compiles/renders outside the session and commits only if the
captured revision is still current. `replaceMediaId` explicitly preserves existing
clip placement; incompatible source ranges fail. Old MOV generations remain on disk
for Undo. Paths refer to the machine running Kachinco, not the MCP client's host.


## Scoped live access (Issues #13 / #19)

`Flamoris.Mcp.Core` 1.4.0 supplies official SDK 2.2.0 protocol handling, a
same-user/local-only named pipe, transient 256-bit capability, Read only / Edit
permissions, request limits, cancellation, diagnostics and status projection.
`KachincoMcpHost` marshals onto the WPF dispatcher. There is one EditorSession,
Project, history and monotonic revision; Core never owns these authorities.

Kachinco registers closed `HostTool<T>` DTOs over its existing operations. The
command registry explicitly allows or denies every current `EditCommand` type.
The schema `input.commands.items.oneOf` and decoder reject unknown/duplicate fields,
missing constructor fields, invalid nulls, enum names and integer ticks. Batches
have 1–64 commands. Domain validation and atomic rollback remain in EditorSession.

### Wire compatibility change

Call `mcp.context` with `{}` to obtain `runtimeId`, transient `documentToken`,
revision and permission. Kachinco tools now take Core's `{ input, guard }`
envelope. Queries require `input`; guard is optional. Mutations require a guard
with runtime/document identity and decimal-string `expectedRevision`.
`expectedRevision` is no longer an application input field. Example:

```json
{
  "name": "edit_batch",
  "arguments": {
    "guard": {
      "runtimeId": "<mcp.context runtimeId>",
      "documentToken": "<mcp.context documentToken>",
      "expectedRevision": "1"
    },
    "input": {
      "commands": [{
        "type": "SetTrackEnabled",
        "sequenceId": "00000000-0000-0000-0000-000000000002",
        "trackId": "00000000-0000-0000-0000-000000000005",
        "enabled": false
      }],
      "dryRun": false
    }
  }
}
```

`undo`/`redo` use empty `input` and the same required guard. `get_project` keeps its
v2/v3/v4 Project envelope, string revision, current UI context and shared history flags.
Domain results retain `success`, string revision and structured diagnostics.
Clients must check domain `success` as well as MCP `isError`: Core's `isError`
represents boundary failures, whose structured/text content contains
`{ "error": { "code": "stale_revision" } }` (or other Core error codes).
No application-local JSON-RPC error mapping or protocol negotiation remains.
Core 1.4.0 uses official C# SDK 2.2.0's modern 2026-07-28 and legacy initialization.

### Permission and lifetime

Read only admits inspection, Clapper resolution and bounded Recipe validation.
Edit adds ordinary typed edits and shared history; it never grants a filesystem
path. `CreateProject`, `RegisterMedia`, `RelinkMedia`, `SetGeneratedProvenance`
remain forbidden. `recipe_generate`, `export_start`, `job_status`, `job_cancel`
are unregistered (`unsupported_capability`) until separately reviewed source/output
permissions exist. UI import, generation, export and retention of generated files
for Undo/Redo remain unchanged.

Every enable creates a fresh `flamoris-...` pipe and capability. Connection copy
provides transient client-launch JSON (`command`, `args`, `env`). Pass the capability
only in `FLAMORIS_MCP_CAPABILITY`, never argv, persistent client settings, Project
or logs. The bridge removes its inherited environment variable at startup.

Stop, permission rotation and shutdown revoke the application grant and close
active/waiting connections. New/Open, replacement and Undo-to-no-document keep
the connection and update document-instance identity, even on same-ID reopen.
Old guards, pending results and document-scoped uploads/downloads cannot follow a
replacement or be resurrected by Redo. Failed/cancelled loading preserves the target.
`mcp.context`/discovery work without a project; document tools return `no_document`.
See [startup lifetime](mcp-startup.md).

Every mutation enters `RequestContext.CommitAsync` once and uses the ordinary
session operation. Core checks guard/permission/busy/cancellation immediately before
that callback; EditorSession checks cancellation before history changes. Prepared
work cannot commit after a cancelled/expired/revoked request. A commit itself may
remove the document while keeping its application connection: a lost/cancelled
response requires fresh context and inspection, not automatic retry. No hidden rebase or
request deduplication exists.

Healthy idle has no deadline. Started-frame deadline: 2 minutes; request: 15 seconds;
write: 5 seconds. Input is strict UTF-8, depth bounded, at most 4 MiB per frame;
concurrent requests are bounded by Core (default four). One bridge attaches at a
time. Core status supplies endpoint availability (green), authenticated connection,
and foreground activity; it does not identify a particular AI. Kachinco projects
busy/active pointer gestures and retains normal editing when transport fails.

## Media source formats (Issue #15)

`MediaKind.Mov` / `MediaKind.Wav` remain the persisted video/audio kind tokens.
`MediaSourceFormats` exposes the extension policy; Infrastructure probe validates
actual container, selected stream and duration. MP4 follows the video path; MP3/M4A
follow the audio path. Relink may change container within a kind while retaining
asset/clip IDs and source ranges. See [ADR 0006](decisions/0006-media-import-formats.md).
This does not grant MCP file access: external raw registration/relink remain denied.


## Visual automation and local Effect Library

- `SetClipPropertyCurve(sequenceId, clipId, curve)` replaces one property atomically;
  empty points removes it. `Add/Update/DeleteClipPropertyPoint` edit stable IDs.
- Properties: `X`, `Y`, `ScaleX`, `ScaleY`, `RotationDegrees`, `Opacity`.
  Point fields: `id`, decimal-string `tick` (signed clip-relative), finite `value`.
- `get_project` exposes Image assets and complete appearance automation in v4.
  Existing raw RegisterMedia/RelinkMedia permission policy remains unchanged.
- Explicit desktop library opt-in adds `effect_list`, `effect_get`, `effect_save`,
  `effect_capture`, `effect_apply`, `effect_delete`. List/get are queries; other
  operations require Edit grant and guarded expected document revision.
- `effect_save` creates an ID, or updates with `expectedVersion`; name changes use
  the same operation. Version is checked under an exclusive library lock. Definitions
  use schema/API 1 and either normalized visual curves or restricted Recipe source.
- `effect_apply`: `{id, sequenceId, clipId, parameters?, dryRun?}` applies curves;
  `{id, sequenceId, clapperId, dryRun?}` binds a Recipe. Exactly one target is required.
  Parameters are `intensity` [0,1], `durationScale` (0,100]. Recipe output generation
  remains an explicit desktop action through RecipeGenerationService.
- Root comes solely from user settings. MCP cannot supply file paths, change root,
  run arbitrary code, or bypass native history. Library file edits are user-asset
  operations outside project Undo/Redo; applying to project shares project history.


## Read-only preview image (Issue #72)

`preview_frame` (Hub: `kachinco.preview_frame`) accepts the ordinary envelope:

```json
{"input":{"sequenceId":"<UUID>","timeTicks":"88200000","output":{"format":"jpeg","width":960,"quality":85}}}
```

`guard` optionally pins runtimeId/documentToken/expectedRevision. Time uses
35,280,000 ticks/second; nearest frame, ties forward, bounded to final valid frame.
The exclusive sequence end is invalid. Output defaults to JPEG/960/85; PNG rejects
quality. Width 64–1920 is a maximum; output also fits 1920px height and 2,073,600
pixels, preserves aspect ratio and never upscales. A portrait 1080×1920 request with
width 540 returns 540×960. Maximum image bytes: 1 MiB; retry smaller/JPEG on
response_too_large. Source canvas limits: 4096 per axis, 8,294,400 pixels, 64 active
video layers. One capture per window, 15-second Core deadline, CPU composition.

Success includes an actual `image` content block (base64 in the MCP protocol), plus
structured/text metadata: runtimeId, documentToken, projectRevision, sequenceId,
requestedTimeTicks, resolvedFrameIndex, resolvedTimeTicks (all int64 values as
strings), width/height, mimeType, encodedBytes, JPEG quality or null for PNG. Bytes
are never embedded in the metadata. It captures fully composed project content;
no selection/Clapper overlay, UI screenshot, file export or playback movement.
Concurrent capture returns busy. Mid-render edit or Save As returns stale_revision;
document replacement invalidates the captured target and rejects the old result
without revoking the application grant. Missing media returns MEDIA_MISSING;
ordinary renderer diagnostics, authorization, cancellation and timeout stay intact.
See [ADR 0017](decisions/0017-mcp-preview-frame.md) and
[Windows/Hub acceptance](../staging/windows-issue72.md).

## Clip speed and bounded single-clip transfer (#78–#79)

`SetClipSpeed(sequenceId, clipId, playbackRate)` accepts 1, 2, 4 or 8 in the shared
`edit_batch`. Queries/project files expose rate and exact source span in schema v5.
`clip_download_begin/status/read/cancel` are read-only derived-output tools, with
ordinary host/grant guards and immutable render revision. See
[ADR 0019](decisions/0019-clip-speed-and-download.md) and
[client usage](clip-speed-and-download.md) for format, range, disabled-state,
resource/cancellation, byte metadata and pinned Hub catalog contracts.

## Caption styles (#95, ADR 0022)

`get_project` includes nullable caption `style` in conditional schema v7.
Existing `edit_batch` accepts `SetCaptionStyle(sequenceId, captionId, style)`
(full style or null to reset) and `PatchCaptionStyles(sequenceId, captionIds, patch)`.
Patches preserve omitted/null fields on each caption; explicit IDs (1–4096 unique)
are atomic and share one Undo entry. Both retain existing Edit/document/revision guards.

Example command inside the existing guarded `input.commands` envelope:

```json
{"type":"PatchCaptionStyles","sequenceId":"<sequence UUID>","captionIds":["<caption UUID>"],"patch":{"fontFamily":"Arial","fontSize":64,"color":"#FFFFFF"}}
```

Style fields: fontFamily, fontSize, color, outlineColor, outlineWidth, x, y,
maxWidth, alignment (Left/Center/Right), verticalAnchor (Top/Center/Bottom),
shadowEnabled, shadowColor, shadowX, shadowY. Size/outline/shadow values are reference
pixels at short canvas edge 1080. x/y anchors are 0–1 canvas fractions; maxWidth
is .05–1 canvas width. Colors are #RRGGBB or #AARRGGBB. Font sizes 1–500, outline
0–100 and shadow offsets -500–500. Missing families warn/use Yu Gothic in Windows.

SRT preserves text/time only. Refresh Hub's existing edit_batch descriptor from
the producer fixture when deploying; tool names/count remain unchanged.

## Bounded MCP project inspection (ADR 0039 implementation proposal)

`get_project` keeps its existing small full result for empty input or
`{"view":"full"}`. Full query JSON is limited to512KiB; oversized documents
return the small `project_snapshot_too_large` error without disconnecting.
Native project loading/codec bounds are unchanged.

For larger projects use `{"view":"summary"}` first, then one collection:

| view | Required selectors | Returned metadata |
| --- | --- | --- |
| assets | none | Stable asset IDs/names/paths/kinds/times; composition/provenance presence |
| sequences | none | Sequence IDs/settings/durations and child counts |
| tracks | sequenceId | Semantic track order, kinds/enabled and item counts |
| clips | sequenceId, trackId | Timeline/source ranges, base appearance/audio, curve counts and program presence |
| captions | sequenceId, trackId | Caption IDs, decimal-string ticks, text/enabled/style |

Collection inputs accept integer offset/limit (default0/32, maximum64). Responses
include view, revision, projectId, items, total, offset, limit and nextOffset.
Assets/sequences sort by ordinal UUID. Tracks retain semantic array order;
clips/captions sort by start ticks then ordinal UUID. Offset equal to total yields
an empty page; larger offsets fail. Unknown, duplicate, irrelevant or missing
selectors fail. Keep the runtime/document and returned revision in the query guard
across pages; restart inspection on stale_revision.

Metadata pages are limited to256KiB UTF-8 JSON. Reduce limit on
`project_query_too_large`. Embedded outlines/composition/provenance/program
bodies and automation/volume point arrays are intentionally absent; presence and
count fields identify them. These projections are never project-file documents
or import data. No file read, path registration, edit, save or lifecycle grant is
added. Deploy the producer and refreshed corresponding Hub get_project schema
together; source/CI are separate from live acceptance.

## Write-once workspace media registration (#144, ADR 0040)

`media_import_begin/status/finish/cancel` add an operator-opted-in, Edit-only route
for existing media under the active configured media directory, up to 10 GiB.
All use the current runtime/document/revision guard. Preparation hashes/probes as
a cancellable bounded job without editing/saving. Explicit finish accepts that
job's readyVersion and commits ordinary RegisterMedia once. Undo/Redo retain the
original. Durable receipts distinguish current asset presence from historical
commit; unknown results and restart never replay an edit. No automatic Files ack,
media copy/delete, arbitrary path grant or project schema change. Existing upload
bounds/schemas and generic edit_batch registration restrictions remain unchanged.
See [operator and recovery guide](workspace-media-import.md). This feature is not
enabled or deployed by a merge; physical Files/publication/NAS acceptance is separate.
