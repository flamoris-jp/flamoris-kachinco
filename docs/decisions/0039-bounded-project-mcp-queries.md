# ADR 0039: Bounded native-project MCP queries

Status: implementation proposal for Issue #142; physical deployment is separate.

## Problem

The native project codec accepts substantially more authoring data than one
reverse-connector frame. Embedded text outlines and pixel/recipe programs can
make a valid project unsuitable for whole-document MCP inspection. MCP Core
serializes JSON in both text content and structuredContent. Its reverse connector
and Hub bound complete frames to 4 MiB. An oversized result can therefore break
the connection although ordinary context queries and project loading work.

## Decision

Keep one `get_project` query over the existing native snapshot. Its default
`view: full` preserves the existing result shape for small projects; both the
native document and final query value must fit 512 KiB of UTF-8 JSON. A larger
full result yields `project_snapshot_too_large` before transport serialization,
without an edit, retry, grant revocation or truncated document.

Add explicit `summary`, `assets`, `sequences`, `tracks`, `clips` and `captions`
views. Summary returns project identity/name and counts. Collection views use
offset/limit (default 0/32, maximum 64 items) and return total/nextOffset plus
the snapshot revision. Assets and sequences use ordinal UUID order; tracks keep
bottom-to-top semantic order; clips/captions use start ticks then ordinal UUID.
Tracks require sequenceId; clips/captions also require trackId. Irrelevant,
unknown or duplicate selectors are rejected, not ignored.

Metadata deliberately omits TextComposition, provenance bodies, PixelProgram,
automation/volume point arrays and recipe bodies. Presence/count fields identify
these omissions. Metadata views are query projections, not valid project-file
documents and never a persistence/import shortcut. Caption text/style and small
frame-warp parameters remain queryable. Other detailed authoring queries can be
added under their own bounded contracts when required.

Every metadata response must fit 256 KiB UTF-8 JSON. A page that is still too
large yields `project_query_too_large`; callers reduce limit. Neither result
budget changes the native file codec, history, rendering, input limits, or the
shared transport's frame limit. The conservative budgets leave room for the
duplicated SDK result and JSON escaping. Tests measure the actual SDK envelope,
including Unicode and a generated native project whose legacy result exceeds
4 MiB.

Queries remain ReadOnly/Query operations with existing runtime/document/revision
guards and no foreground activity. Clients pin the returned revision in
expectedRevision across pages, restarting inspection on stale_revision rather
than joining snapshots from different revisions. No new session/job/cache,
filesystem read grant, arbitrary path, registration or lifecycle operation is
introduced. Small full reads remain compatible; large full reads intentionally
require explicit metadata queries.

## Rollout

Producer discovery changes get_project's input schema/description but adds no
tool name. Refresh the installed CLI/Windows package and the corresponding
reviewed Hub catalog together. A source merge or CI result does not prove a
physical update, a matching deployed catalog, or a successful live query. Shared
media-file registration is separate from this read-path repair.
