# Explicit Kachinco LIME catalog rollout

CLI 0.1.4 adds `author_script` and `text_outlines`; 0.1.5 adds RegisterKineticText
to edit_batch so AI can create the first embedded text asset. Updating a producer does not
edit a deployment-local Hub catalog. The 0.1.3 EditNote enum also changes the
existing `edit_batch` schema. Updating just the two new names is insufficient
when upgrading an older producer/catalog pair.

`refresh-kachinco-lime-catalog.py` is an operator tool for the existing Hub Docker
host. It requires Python 3, Docker access and the exact accepted release catalog
SHA-256. It downloads only CLI 0.1.5's fixed public catalog URL, verifies the
caller-supplied digest, discovers the existing managed catalog bind mount from
Docker and uses the installed Hub's own YAML/schema parser. It does not read an
environment file or credential value.

Default invocation is a dry-run. Supply `--apply` explicitly to replace the
selected descriptor atomically, preserving owner/mode and retaining a `.bak` copy,
then restart the Hub. Other upstream files and all top-level identity/connection
fields remain unchanged. Duplicate identities, mismatched product/namespace,
extra existing tools that would be removed, invalid schemas and changed files
are rejected. A restart failure leaves the backup and reports failure; it does
not silently restore over subsequent operator changes.

```sh
python3 ops/refresh-kachinco-lime-catalog.py --catalog-sha256 EXACT_RELEASE_SHA256
sudo python3 ops/refresh-kachinco-lime-catalog.py --catalog-sha256 EXACT_RELEASE_SHA256 --apply
```

Coordinate this with the compatible producer update. Old-producer/new-catalog
and new-producer/old-catalog can temporarily fail the Hub's exact schema check.
Verify Updater health, then fresh Hub discovery (19 tools), `mcp.context` and
`author_script` returning data from a small list/loop program. Next verify a native
geometry edit/preview/export through the same live connection. Do not call this
deployment complete merely because a release or container health check passed.

The helper's four deterministic tests run against the real Hub parser on
`PYTHONPATH`; they cover metadata/other-file preservation, query additions and
schema replacement, refusing dropped tools, duplicate/wrong identities and
invalid-schema rejection. These tests do not claim live deployment acceptance.
