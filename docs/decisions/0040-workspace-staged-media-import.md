# ADR 0040 — Register write-once workspace media without retransferring bytes

Status: implementation under #144; installation, operator opt-in, physical NAS and
large-file acceptance remain separate. No release/version/Updater change.

## Boundary

Files owns transfer and publication. Kachinco hashes and probes an existing file
inside its active configured `media/`, then explicitly registers that same file
through the sole native EditorSession and ordinary RegisterMedia. No media copy,
move, delete, permission change, implicit clip insertion or provider credentials.
Existing upload schemas/512 MiB/128 KiB limits and generic edit_batch restrictions
remain unchanged. Project codec/schema is unchanged.

Four Edit-only guarded tools are added: media_import_begin/status/finish/cancel.
A caller UUID is both import job ID and asset ID. Input is a portable relative
name, decimal-string size (1–10,737,418,240 bytes) and lowercase SHA-256. Reject
unknown/duplicate fields, absolute paths, URLs, traversal, hidden components,
reserved Windows names, links, reparse points, hardlinks and unsupported formats.
MCP Core's existing Mutation classification gates all four tools on Edit; status
only reads job state and never changes project/history/revision.

## Publication trust is mandatory

The operator must attest `sourcePolicy: writeOnce` only after checking Files and
server-side access controls. Published payloads and their parent namespace must
not be overwritten, replaced, renamed or removed. All write handles/mappings must
be closed before publication; publish atomically without replacement. New content
uses a new name. A client read-only mount or flock alone does not establish this.
Kachinco cannot enforce the behavior of arbitrary NAS writers or administrators.
Unmanaged shares are unsupported; no weaker fallback or elevated access exists.
Files 0.5.0 transfer success alone does not prove these guarantees. This remains a
rollout gate and may need a separate Files change.

Linux uses an x64/glibc statx-based native fingerprint and component-relative
openat with O_DIRECTORY/O_NOFOLLOW (all parents), rejects nested mounts below
media, requires returned identity/version fields and one link. Windows pins the
entire parent chain without delete sharing before opening each child, rejects
reparse points, reads VolumeSerialNumber plus 128-bit FileId and keeps read-only
sharing on the file. Hash/probe use a retained handle and protected path;
identity/version/path are checked around preparation and in finish preflight.
Cross-platform file ID values are not comparable. SHA-256/size bind the Files
receipt to content, while each host separately observes native identity.
After commit/expiry/cancel handles close; long-term stability comes from the
publication contract, not from indefinitely retained handles. Unknown providers,
missing statx fields, remount/version mismatch and link ambiguity fail closed.

## Lifetime, budgets and explicit commit

Preparation is an explicitly scoped background exception to ADR 0005's generic
external-file-job prohibition. It cannot access an editor, save or acknowledge
Files. Keep the ordinary 15-second request deadline. Admit at most two unfinished
jobs per store; one process-wide hash/probe lane is held until actual worker exit.
Hash uses a 1 MiB buffer, caps actual read bytes at the declared size, and compares
full SHA-256. Queue timeout 10 minutes, preparation timeout 2 hours, probe timeout
60 seconds with existing probe output limits. The additional 512 MiB probe-process
memory cap discussed in the review is not claimed; existing IMediaProbe/native
process controls remain. Ready expires after 10 minutes, unaffected by polling.

Job cancellation, grant revocation, document replacement and shutdown cancel the
worker. Noninterruptible NAS calls may delay actual exit: show Cancelling and keep
admission occupied until it exits. No session/UI lane hashes or probes the file.
Successful preparation only publishes Ready plus a fresh readyVersion and probe
metadata; it does not dirty, edit or save. finish accepts readyVersion and a fresh
guard, performs cancellable preflight outside CommitAsync, then enters CommitAsync
once. A bounded local journal intent is flushed in the callback before Execute;
cancellation is checked again after that flush. No large-file I/O or probe runs
in the callback. The held lease and publication contract cover the preflight gap.

Execute uses ordinary RegisterMedia, project-relative SourcePath and shared
history. All post-Execute failure paths preserve the consumed ID. Notifications
cannot uncommit. CLI marks dirty then schedules configured autosave on the normal
host lane after the callback. Explicit project_save remains available. Successful
saves report the exact saved snapshot's asset presence in receipts; save failure
never means registration should be replayed. Windows uses ordinary UI save. An attached import store or workspace-relative
media references prevent Save As from silently changing the base directory;
disconnect/replacement clears the transient attachment state.

## Receipts and recovery

An exclusive local append-only journal stores small checksum-protected records,
flushes before returning durable receipt states, and keeps consumed IDs. Limit:
4,096 jobs/64 MiB; each encoded line <=16 KiB. Capacity/corruption fails closed;
no age-only media or receipt deletion. Control root must be operator-created,
durable and separate from media (CLI also separates it from projects/exports).
Do not put it on the uncertain source NAS. Directory creation durability is
flushed on Linux. These records are not another project or editing authority.

Native memory commit, receipt append and project checkpoint are not one atomic
transaction. Intent without a proven result recovers as OutcomeUnknown. Other
unfinished jobs recover Interrupted and cannot finish; reprepare explicitly under
new identity/guards. Committed records remain historical even if currentAsset is
absent after Undo or restart. finish retries return the old receipt without
Execute; never infer nonexecution solely from an absent asset. No automatic
replay, resurrected Undo, inherited grant/token or automatic new-UUID retry.

Status may inspect historical receipts only in the same configured workspace and
project UUID under current guards. File-system path binding is fixed by host
configuration/journal namespace. An old prepared token never authorizes a new
document. Redo uses native history, not the import job; persistence of Undo history
across process restarts is unchanged.

## Files acknowledgement

Kachinco does not call Files/Dropbox. The orchestrator retains the mapping of Files
exchange job/revision/destination/digest to import job/asset UUID. Acknowledge
application_received only after registration, checkpoint and actual application
use verification, with the original Files job_id and digest. Probe is not full
media playback. Inspect existing receipts before retrying an uncertain ack.
Ack failure does not roll back registration. Disable automatic deletion; ack is
not permission to remove production media. If Files cleanup cannot be separated
from original retention, withhold ack and record that reason. Work has not acquired
the original bytes merely because Kachinco registered them.

## Acceptance

### Scoped publication in a mixed editable workspace

The operator may optionally configure `importRelativePrefix`, a validated portable
directory relative to the existing active `media/`. CLI and local desktop settings
use the same store-level restriction. A begin name must retain this prefix and a
component separator with ordinal matching; reject other names before receipts,
worker admission, hashing or probing. Full name/format/native identity checks are
unchanged. Registration still retains the ordinary project-relative
`media/<prefix>/...` path. No project schema, root-selection API or tool schema
changes. Status and consumed receipts remain historical; tighter configuration
never licenses a replay. If omitted, the operator still attests the whole-media
contract of the original implementation; do not apply that default to a generally
editable share. The setting restricts eligibility, not filesystem permissions.

Files' separately provisioned managed write-once prefix can provide server-side
publication/retention for this domain. It is not inferred from transfer success:
verify its actual namespace protections, exclusive trusted publisher UID, read-only
completed files/directories, disabled cleanup and consumer identity on the target.

Linux/Windows guarded-job, native file identity, real media, cancellation,
revocation, expiration, version/digest failure, registration failure, Undo/Redo,
restart, corrupt journal and unknown-intent tests are required. Pin producer/Core
schemas and review Hub catalog separately at installation. Physical 10 GiB,
CIFS/NFS/SMB, NAS interruption and real production codecs remain manual acceptance,
not inferred from synthetic tests or a successful source merge.
