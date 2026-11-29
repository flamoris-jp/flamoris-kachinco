# ADR 0035 — Embedded kinetic text registration through ordinary edits

Status: implementation candidate, 2026-11-29.

## Problem

Live CLI 0.1.4 can generate a new native composition with `author_script`, but
MCP `SetTextComposition` requires an existing KineticText asset. A project with no
such asset cannot reach preview/export through AI alone. Generic `RegisterMedia`
and filesystem/lifecycle operations intentionally remain forbidden over MCP.

## Decision

Add native `RegisterKineticText(mediaAssetId,name,textComposition)` as an ordinary
typed edit, also exposed in the existing guarded `edit_batch`. Native code parses
and validates the embedded composition, derives duration and constructs a fixed
`embedded-UUID.ktproj` identity. No user path, URL, file read/write, font install
or automatic source execution is introduced. Missing/extra fields are rejected.

The existing KineticText asset codec/rendering remains authoritative. Registration
can share a native transaction with CreateSequence/AddTrack/InsertClip; failure,
dry-run, revision guards and Undo/Redo retain their normal behavior. Existing
asset edits continue to use SetTextComposition. Project formats do not change.
Add capability 8388608; matching packages require mask 15859711.

## Acceptance

- Register, insert, save/reopen and Undo/Redo using one real MCP transaction.
- Reject paths, malformed geometry, duplicate identities and read-only/stale
  requests without changing project/history.
- Keep generic RegisterMedia/RelinkMedia forbidden. Refresh only edit_batch in
  the deployed Hub catalog, retaining all 19 tools and connection settings.
- Verify live author_script -> new embedded asset -> native preview/export.
