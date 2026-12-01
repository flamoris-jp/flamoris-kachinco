# Shared script authoring — development implementation

Kinetai, effects and transitions use `ScriptAuthoring`: one supervised WASI
CPython/Wasmtime runtime, one data protocol and common source/input/result storage.
This development feature is not deployed to Mango/LIME. Old Recipe and kinetic
expression programs remain compatible; opening saved data never executes source.

## Write Python, operate on data

Define `build(inputs)` returning JSON data. Ordinary Python lists/dicts, indexing,
loops, comprehensions, helper functions and supported stdlib modules are available.
`SOURCE` and `SEED` are supplied to the guest for explicit provenance/randomness.
The script has no native project/session, host filesystem path or service token.

- `kinetai`: return a full ordinary `.ktproj`; arbitrary authored M/L/C/Z contours,
  fills, timing, position and sampled animation are validated by native Kinetai.
- `effect`: return a v1 Effect Library curve definition; application produces
  ordinary native property commands.
- `transition`: return `{outgoing:effectDefinition,incoming:effectDefinition}`;
  both clips receive one atomic native command batch, sharing Undo/Redo.
- `data`: author numeric/JSON data for further operations; no project mutation.

The effect/transition adapters accept either existing property curves or a generic
`kachinco-script-frames` pixel pack. Python may compute arbitrary RGBA/mask data
with bytearrays, arrays and loops. Pixel packs are validated by native RGBA decode
and materialized as ordinary Image assets/clips in a native project. Their saved
source/inputs accompany that project. Streaming large batches is not implemented;
current bounded batches are materialized before native preview/export.
There is not yet a common graphical script-editor panel in the main application;
CLI and registered MCP queries provide the entry points described here.

`script outlines` / MCP `text_outlines` exposes actual cached native font/Glyph
outlines as editable numeric snapshots. The snapshot contains actual shape data,
unit origins and resolved font names; persist it as input so later rendering does
not depend on resolving the font again. Verify the font/asset's license before
redistributing derived geometry. The included Noto example uses OFL fonts.

## Run and apply

Install the pinned dependencies into a new directory (Windows/Linux x64):

```sh
python product/packaging/install-script-runtime.py /absolute/new/script-runtime
kachinco script outlines gothic.ktproj --output gothic.json
kachinco script outlines mincho.ktproj --output mincho.json
kachinco script run --kind kinetai --source font-morph.py --inputs inputs.json --runtime /absolute/new/script-runtime --output morph.script.json
kachinco script result morph.script.json --output morph.ktproj
kachinco kinetai add movie.fkproj --composition morph.ktproj --output with-text.fkproj
kachinco export with-text.fkproj --encoder cpu --output movie.mp4
```

The [font morph example](examples/shared-script/font-morph.py) expects `inputs` to
contain `gothic`, `mincho` snapshots and a Kinetai `template`. Its three explicit
contour pairs target Noto Sans/Serif CJK JP 「あ」. This is authored correspondence,
not a generic automatic matcher. Original cubic endpoint paths are preserved;
intermediate frames use equal-arclength samples and opposite winding for holes.
Edit the script/data to change the morph, colors or trajectory without adding a new
native named effect.

For existing host clips:

```sh
kachinco script run --kind effect --source effect.py --inputs effect-inputs.json --output effect.script.json
kachinco script apply movie.fkproj --document effect.script.json --clip UUID --output effected.fkproj
kachinco script run --kind transition --source transition.py --inputs transition-inputs.json --output transition.script.json
kachinco script apply effected.fkproj --document transition.script.json --clip OUTGOING_UUID --incoming INCOMING_UUID --output transitioned.fkproj
```

Use `--asset UUID` to replace an existing KineticText composition from a Kinetai
script document. Native revision/identity/range validation remains authoritative.
Output paths must be new, publication is atomic, and loading/result extraction
never runs the saved source. Re-run is explicit with retained inputs and seed.

For a project with no KineticText asset, CLI 0.1.5 also exposes the ordinary native
`RegisterKineticText` command in MCP `edit_batch`. Supply `mediaAssetId`, `name`
and the generated composition as the `textComposition` JSON string. The native
core derives duration and an embedded identity; no path is accepted or opened.
Combine registration with CreateSequence/AddTrack/InsertClip in one guarded batch,
then use preview_frame/export_begin normally. Generic RegisterMedia stays forbidden.

MCP producers (companion, main editor and headless host) register `author_script`
and `text_outlines`. `author_script` is a read-only authoring query; it returns the
validated document and does not apply it. Persistent edits use the usual guarded
native commands. Runtime paths are operator configuration, not MCP parameters.
Live Hub/installed producer acceptance remains separate from source registration.
MCP transport frame limits may be smaller than the authoring data budget: these
queries currently return inline JSON. Use CLI for large compositions/pixel packs
until chunked result/apply transport is delivered; only small read-only MCP
requests are covered by the current integration test.

## Frame-evaluated displacement

For still-image depth parallax and masked local displacement, use the
[frame-warp descriptor](frame-warp.md) through `SetClipFrameWarp` rather than
materializing a full RGBA frame pack. Python may generate the small descriptor
with the existing `data` domain; native preview/export evaluates each frame.
The bounded CPU primitive does not introduce arbitrary per-frame Python/shaders.

## Pixel processing

The same `effect`/`transition` runner accepts `{format:"kachinco-script-frames",
version:1,width,height,fpsNumerator,fpsDenominator,frames:[{rgba:"BASE64"},...]}`.
RGBA is 8-bit straight-alpha SDR, row-major; each frame must contain exactly
width*height*4 bytes. Unknown fields, invalid clocks/dimensions/base64 and partial
frames fail before any files/project are published.

```sh
kachinco script snapshot first.fkproj --time 1 --output first.json
kachinco script snapshot second.fkproj --time 1 --output second.json
# Prepare inputs.json with {"a": firstSnapshot, "b": secondSnapshot}.
kachinco script run --kind transition --source wipe-pixels.py --inputs inputs.json --output wipe.script.json
kachinco script materialize wipe.script.json --output wipe-project
kachinco export wipe-project/frames.fkproj --encoder cpu --output wipe.mp4
```

Snapshots use the existing native quarter-resolution preview. Source IDs/tick and
RGBA data are explicit inputs; no host file paths are passed into the guest.
[Pixel wipe](examples/shared-script/wipe-pixels.py) and
[pixel effect](examples/shared-script/effect-pixels.py) are ordinary Python data
programs, not dedicated native effect implementations. `materialize` publishes a
new folder atomically containing PNG assets, `frames.fkproj` and
`authoring.script.json`. Normal media/project operations place its output in a
larger edit. Existing clips are not overwritten implicitly. Full-song streaming
and direct existing-clip replacement are separate future delivery, not claimed.

## Isolation and limits

CPython executes only inside Wasmtime's WebAssembly capability sandbox. The host
never exec/evals supplied source. Only the interpreter stdlib and trusted bootstrap
are preopened, read-only. No project tree, home directory, writable directory,
host environment, network socket or process launcher is granted. WASI clock/random
are fixed/seeded; sleep polling is disabled. No ordinary Python fallback exists.

Pinned release archive hashes and a compiled per-platform file inventory hash
bind the installed interpreter and host wheel. Every invocation checks every file
and rejects missing/extra/modified files, replaced inventories and links. Download
occurs only during operator/package setup, never in response to script contents.
Upstream CPython and Wasmtime licenses remain in the installed runtime tree.

The guest has 256 MiB linear memory, bounded table/instance counts, 20 billion
fuel units, 64 MiB stdout and 32 KiB stderr. The parent admits one active job per application and applies a 30-second wall
limit and bounded pipe reads; Windows uses a 1 GiB process Job limit, Linux host
CPU/core/file limits apply. Source is at most 64 KiB and script documents/inputs/
results at most 64 MiB. These are actual execution/data budgets, not a 64-loop
unrolling ceiling. Existing destination-native size/geometry limits also apply.

Partial/invalid output, timeout, cancellation or runtime failure publishes nothing.
The native destination validates data independently of the guest bootstrap, which
is not a security boundary. A hostile guest may replace its own Python objects;
it still has only the WASI capabilities granted by the trusted host.

This is not an OS namespace/VM implementation or a claim of zero residual risk.
Wasmtime, CPython and native validation bugs remain dependency risks. Adversarial
integration tests exercise the real guest; OS/device/deployment acceptance is
reported separately. See [ADR 0034](decisions/0034-shared-script-authoring.md).
