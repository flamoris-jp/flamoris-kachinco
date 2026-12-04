# Workspace media import — Files / Dropbox handoff

This source feature is opt-in. Merging it does not install a build, change running
services, refresh a Hub catalog or enable a source directory. See [ADR 0040](decisions/0040-workspace-staged-media-import.md).

## Operator configuration (at a separately chosen installation time)

First verify server-side write-once publication and permanent retention of the
active project's `media/`. Close all writer handles before final publication,
publish without overwrite, and use a new filename for revisions. A read-only
consumer mount cannot prevent writes from other clients. Current Files guarantees
must be checked separately. Do not enable the feature merely because transfer
completed or a hash matched once.

CLI: add the required policy/journal strings and optional prefix to the operator-owned workspace.json, preserving
existing projectsRoot/projectName/temporaryExportRoot/requiredMount:

```json
{"sourcePolicy":"writeOnce","importJournalRoot":"/data/projects/media-import-control","importRelativePrefix":"published"}
```

Create the separate durable **local** control directory with appropriate service
permissions first. Do not place it inside media, projects or temporary exports.
Without these fields, calls return import_not_configured. Configuration is read on
normal restart; no remote root-selection API is added.

CLI 0.1.11 adds optional `importRelativePrefix`. On a mixed editable workspace,
set it to the protected publication directory relative to the existing `media/`.
`relativeName` still includes that prefix, for example
`published/<Files-exchange-UUID>/take.mov`. Other names are refused before jobs,
hashing, probing or history changes. Matching is ordinal and component-bounded;
`published-other/` is not eligible. The full existing name/format/link/version
checks still apply. Without this field the previous whole-media-directory
attestation is retained for installations where that entire directory is managed
write-once. Do not use whole-directory opt-in on an ordinary editable share.

Files 0.5.1's separately provisioned managed write-once prefix can satisfy the
publication side when its actual server principals, append-only namespace,
read-only completed files/directories, retention and consumer mount are verified.
Transfer to that prefix with the final name initially; do not chmod, rename or
move a previously acknowledged destination to manufacture a protected receipt.

Windows: local operator file
`%LOCALAPPDATA%/FLAMORIS/Kachinco/staged-media.json`:

```json
{"projectDirectory":"D:\\Movies\\Jubaku","journalRoot":"D:\\KachincoImportControl","sourcePolicy":"writeOnce","importRelativePrefix":"published"}
```

The open saved project's directory must exactly match. Only its media/ is eligible;
an unsaved/other project is refused. Create both directories first. Do not put
credentials in this file. Remove/rotate configuration while disconnected, not
while a prepared import is waiting.

After installing a matching producer, generate/review the four new schemas from
its catalog (`test/Kachinco.Tests/Fixtures/media-import-tools.json` pins the Core
envelope). Add them to the existing upstream catalog without changing other tools,
credentials or permissions. Source merge does not refresh the deployed Hub.

## F Style Tribal example: a staged Jubaku MOV

1. Keep the existing successful Files exchange job ID. Read files_job_get; do not
   start a new transfer. Confirm destination maps to the active workspace media/,
   source Dropbox revision, size and SHA-256. Example relative name:
   `FStyle-Tribal/0010_jubaku/shot03_v07.mov`, size `3435973837` (~3.2 GiB).
2. Obtain current mcp.context and guarded get_project(summary). Inspect assets
   through bounded pages at a pinned revision; restart inspection on stale_revision.
3. Call media_import_begin with the current guard and input below, then poll status
   for the same jobId. Progress measures bytes read for verification, not transfer.

```json
{"jobId":"11111111-1111-4111-8111-111111111144","relativeName":"FStyle-Tribal/0010_jubaku/shot03_v07.mov","sizeBytes":"3435973837","sha256":"<actual lowercase 64-digit Files digest>"}
```

4. Ready reports verified content, media info, readyVersion and expiry. Review the
   result. Call media_import_finish with the same jobId/readyVersion and fresh
   runtime/document/revision guard. This is a separate explicit API operation;
   it need not add a modal permission question when registration is already authorized.
5. Inspect the returned asset UUID in guarded assets pages. Registration only adds
   media; use ordinary explicit InsertClip/timeline editing for placement.
6. Checkpoint via existing CLI project_save or Windows UI save. Verify intended
   frames/audio through Kachinco's normal decoder/preview. Report the scope checked;
   opening one frame is not verification of an entire movie.
7. With retention confirmed and auto-deletion disabled, record Files
   files_exchange_ack using the **original Files exchange job_id**, matched sha256,
   confirmation application_received. Keep the transfer-to-asset mapping in the
   production notes; the current ack schema has no asset-ID field.

## Limits and recovery

- Supported ordinary images/video/audio only; 1 byte to 10 GiB. No .blend/archive,
  arbitrary host directory, URL, hidden name, traversal, symlink/junction/hardlink.
- At most two unfinished jobs per store, one hash/probe worker process-wide. Queue
  10 minutes, preparation 2 hours, probe 60 seconds, Ready 10 minutes.
- Cancellation is non-destructive. Cancelling remains until actual worker exit;
  blocked NAS kernel I/O is not promised to stop immediately.
- On finish response loss, inspect the original job and asset ID first. Committed
  is historical: after Undo currentAsset may be absent. Retrying finish never
  recreates that asset. Use normal Redo if that is the intended edit.
- Restart invalidates unfinished preparation. Rehash from the start with a new
  explicitly intended job. OutcomeUnknown requires project/checkpoint inspection;
  never automatically retry registration under a new UUID.
- A save/ack failure is separate from registration. Recover that step; keep the
  original. No receipt, age or shutdown automatically deletes media.
- Windows Save As stays in the same directory while an import store is attached or workspace
  media references exist. Disconnecting drops the unfinished attachment; registered
  relative media references still require the original directory. Relocate the complete workspace separately; moving only
  the .fkproj would change the meaning of its relative media paths.
- Journal capacity/corruption stops new work; preserve it for operator recovery.
  Do not delete consumed-ID evidence to make a retry succeed.

The software tests do not substitute for physical Windows/NAS/10 GiB acceptance.
No Files acknowledgement or production mutation is performed by configuration
inspection or source tests.
