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

The effect/transition adapters currently expose existing property curves, not
arbitrary per-pixel/mask processing. The shared runner can compute such data but
its image-buffer streaming/import adapter is a separate unimplemented delivery.
No hidden external movie renderer is used to substitute for that missing adapter.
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
Edit the script/data to change the morph, colors or spiral without adding a new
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

MCP producers (companion, main editor and headless host) register `author_script`
and `text_outlines`. `author_script` is a read-only authoring query; it returns the
validated document and does not apply it. Persistent edits use the usual guarded
native commands. Runtime paths are operator configuration, not MCP parameters.
Live Hub/installed producer acceptance remains separate from source registration.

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
fuel units, 16 MiB stdout and 32 KiB stderr. The parent applies a 30-second wall
limit and bounded pipe reads; Windows uses a 1 GiB process Job limit, Linux host
CPU/core/file limits apply. Source is at most 64 KiB and script documents/inputs/
results at most 16 MiB. These are actual execution/data budgets, not a 64-loop
unrolling ceiling. Existing destination-native size/geometry limits also apply.

Partial/invalid output, timeout, cancellation or runtime failure publishes nothing.
The native destination validates data independently of the guest bootstrap, which
is not a security boundary. A hostile guest may replace its own Python objects;
it still has only the WASI capabilities granted by the trusted host.

This is not an OS namespace/VM implementation or a claim of zero residual risk.
Wasmtime, CPython and native validation bugs remain dependency risks. Adversarial
integration tests exercise the real guest; OS/device/deployment acceptance is
reported separately. See [ADR 0034](decisions/0034-shared-script-authoring.md).
