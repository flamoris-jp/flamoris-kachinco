# ADR 0034 — Shared isolated Python authoring

Status: implementation candidate, owner-approved direction 2026-11-29; not deployed.
Supersedes the AST-only restriction only for the new explicit authoring mode.
Existing Recipe v1 and kinetic v1/v2/v3 remain compatible and are not reinterpreted.

## Decision

Kinetai, effects and transitions use one Python authoring runner and one data
protocol. Ordinary Python collections, indexing, iteration, helpers and stdlib
math are available. The runner accepts only explicit JSON input snapshots and
returns JSON data; it has no project handle, MCP credential or file-output grant.
Destination adapters validate the data, then use ordinary native commands,
project codecs and the existing render/export pipeline. Python does not acquire
an editor session, host timeline clock or a second video renderer.

Run CPython compiled for WASI inside Wasmtime, in a separate supervised process.
The capability sandbox is shared across Windows/Linux; it does not depend on
privileged namespaces. Only the pinned interpreter stdlib is mounted, read-only.
stdin carries selected data/source. stdout/stderr are bounded memory callbacks.
No host home, working directory, project tree, environment, writable directory,
socket, shell or service API is exposed to the guest. There is no native-Python
fallback. The trusted host runs with cleared environment and process limits;
Wasmtime linear-memory limits, fuel and a parent wall deadline bound execution.
WASI time/random imports are deterministic and bounded, not host clock/entropy.

This refines the earlier OS-sandbox proposal: isolation is provided by the
WebAssembly capability boundary, not by claiming that Python -I or a subprocess
is an OS sandbox. An OS namespace launcher was probed in Work and could not
create its network namespace. No permission is escalated or bypassed; the WASI
runner never requests that host operation or grants guest network access.
Wasmtime/interpreter vulnerabilities remain part of the dependency threat model.
Pinned hashes, release provenance, licenses and adversarial tests are required.

## Persistence and adapters

A script document keeps version, domain, source, input snapshots, seed, generated
result and runtime identity. Saving/opening never runs source automatically.
Re-run is explicit; publication validates the whole result before writing new
files or committing one revision-guarded edit. Invalid/cancelled work preserves
existing project/media bytes. Existing identity/history rules remain native.

Initial destination adapters target existing editable native data: full Kinetai
compositions (arbitrary authored Glyph paths and sampled geometry/motion), Effect
Library curve definitions and native transition/property edit batches. Image
buffer processing uses the same runner/data protocol: generic RGBA frame packs
are natively validated and materialized as normal Image assets/clips, with source
and inputs saved alongside. Bounded batches are implemented; long streaming and
automatic replacement of existing clips are not claimed.
The common runner itself does not whitelist a small catalog of named effects.

## Acceptance

- Actual ordinary Python loops/arrays/dicts and source/target point editing work.
- Kinetai, effect and transition adapters invoke the exact same runner.
- Host file reads/writes, credential/environment leaks, subprocesses, sockets,
  runtime modification, traversal and symlink escapes fail in the real guest.
- Infinite loops, allocation bombs, output floods, cancellation and missing or
  modified runtime fail closed; no source reaches host exec/eval.
- Native validation rejects malformed results atomically. Generated data, source
  and inputs survive save/open and use existing native preview/export/history.
- A hand-corresponded Gothic/Mincho 「あ」 morph and spiral renders through Kinetai;
  effect/transition examples reach the ordinary native project pipeline.
- Cross-platform checks and physical deployment are reported separately.
