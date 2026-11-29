#!/usr/bin/env python3
"""Explicit operator rollout for CLI 0.1.5; dry-run unless --apply is supplied.

Run on the Hub's Docker host. Uses the installed Hub's own YAML/schema parser,
changes only its kachinco-lime tool catalog, retains a backup and restarts Hub.
Never reads an environment file or credential value. No installation is performed.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import tempfile
import urllib.request
import uuid

URL = "https://github.com/flamoris-jp/flamoris-kachinco/releases/download/cli-v0.1.5/cli-tools.json"
LIMIT = 2 * 1024 * 1024
CONTAINER = "flamoris-mcp-hub"
PREPARE = r'''
import hashlib,json,pathlib,sys,yaml
from flamoris_mcp_hub.config import Catalog,UpstreamConfig,config_dir
incoming=json.load(sys.stdin)
if not isinstance(incoming,list) or len(incoming)!=19: raise ValueError('Expected CLI 0.1.5 catalog')
names=[t['name'] for t in incoming]
if len(set(names))!=len(names) or not {'mcp.context','edit_batch','author_script','text_outlines'}<=set(names):
    raise ValueError('Missing or duplicated required tools')
entries=[]
for path in sorted(config_dir().glob('*.yaml')):
    if path.name.startswith('_'): continue
    raw_bytes=path.read_bytes()
    raw=yaml.safe_load(raw_bytes)
    if raw is not None: entries.append((path,raw_bytes,raw))
matches=[e for e in entries if e[2].get('id')=='kachinco-lime']
if len(matches)!=1: raise ValueError('Expected exactly one kachinco-lime descriptor')
path,old_bytes,old=matches[0]
if path.is_symlink() or old.get('namespace')!='kachinco_lime' or old.get('product_id')!='flamoris.kachinco' or old.get('transport')!='reverse-websocket':
    raise ValueError('Unexpected descriptor identity')
previous={t['name']:t for t in old['tools']}
if len(previous)!=len(old['tools']) or not set(previous)<=set(names):
    raise ValueError('Refusing to drop duplicate or additional existing tools')
queries={'mcp.context','get_project','clapper_resolve','recipe_validate','preview_frame','export_status','export_read','author_script','text_outlines'}
tools=[]
for tool in incoming:
    if set(tool)!={'name','description','input_schema'}: raise ValueError('Unexpected producer fields')
    name=tool['name']
    annotation=previous.get(name,{}).get('annotations',{
        'readOnlyHint':name in queries,'destructiveHint':name not in queries,'openWorldHint':False})
    tools.append(dict(tool,annotations=annotation))
updated=dict(old,tools=tools)
Catalog([UpstreamConfig.model_validate(updated if p==path else raw) for p,_,raw in entries if raw.get('enabled',True)])
changed=[t['name'] for t in tools if t['name'] in previous and t['input_schema']!=previous[t['name']]['input_schema']]
print(json.dumps({'name':path.name,'original_sha256':hashlib.sha256(old_bytes).hexdigest(),
    'content':json.dumps(updated,ensure_ascii=False,indent=2)+'\n',
    'added':[n for n in names if n not in previous],'changed_schemas':changed}))
'''


def docker(*arguments, input_bytes=None):
    return subprocess.run(["docker", *arguments], input=input_bytes, check=True,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=90).stdout


def write_file(path, data, metadata):
    descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                         stat.S_IMODE(metadata.st_mode))
    with os.fdopen(descriptor, "wb") as output:
        os.fchown(output.fileno(), metadata.st_uid, metadata.st_gid)
        output.write(data)
        output.flush()
        os.fsync(output.fileno())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog-sha256", required=True,
                        help="Expected cli-tools.json SHA-256 from the accepted release")
    parser.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9a-f]{64}", args.catalog_sha256):
        raise ValueError("Expected a lowercase SHA-256")
    with urllib.request.urlopen(URL, timeout=30) as response:
        catalog = response.read(LIMIT + 1)
    if len(catalog) > LIMIT or hashlib.sha256(catalog).hexdigest() != args.catalog_sha256:
        raise ValueError("Release catalog digest mismatch")
    mounts = json.loads(docker("inspect", "--format", "{{json .Mounts}}", CONTAINER))
    matches = [m for m in mounts if m["Destination"] == "/app/config/mcps" and m["Type"] == "bind"]
    if len(matches) != 1:
        raise ValueError("Expected the existing managed Hub catalog bind mount")
    root = Path(matches[0]["Source"])
    if not root.is_absolute() or root.is_symlink() or not root.is_dir():
        raise ValueError("Invalid existing catalog directory")
    prepared = json.loads(docker("exec", "-i", CONTAINER, "python", "-c", PREPARE,
                                 input_bytes=catalog))
    name = prepared["name"]
    if Path(name).name != name or not name.endswith(".yaml"):
        raise ValueError("Invalid descriptor filename")
    target = root / name
    metadata = target.lstat()
    if not stat.S_ISREG(metadata.st_mode):
        raise ValueError("Descriptor must be a regular file")
    original = target.read_bytes()
    if hashlib.sha256(original).hexdigest() != prepared["original_sha256"]:
        raise ValueError("Descriptor changed during preparation")
    result = {"descriptor": str(target), "added": prepared["added"],
              "changed_schemas": prepared["changed_schemas"], "applied": False}
    if args.apply:
        if os.geteuid() != 0:
            raise ValueError("Apply requires root on the Docker host")
        backup = root / (name + ".before-script-" + uuid.uuid4().hex + ".bak")
        write_file(backup, original, metadata)
        descriptor, temporary = tempfile.mkstemp(prefix=".kachinco-catalog-", dir=root)
        os.close(descriptor)
        temporary = Path(temporary)
        try:
            # The exclusive temporary path is ours; preserve the existing owner/mode.
            os.chmod(temporary, stat.S_IMODE(metadata.st_mode))
            os.chown(temporary, metadata.st_uid, metadata.st_gid)
            with temporary.open("wb") as output:
                output.write(prepared["content"].encode("utf-8"))
                output.flush()
                os.fsync(output.fileno())
            if target.is_symlink() or target.read_bytes() != original:
                raise ValueError("Descriptor changed before publication")
            os.replace(temporary, target)
            result.update(applied=True, backup=str(backup))
        finally:
            temporary.unlink(missing_ok=True)
        print(json.dumps(result), flush=True)
        docker("restart", "--time", "30", CONTAINER)
        print("Hub restart completed. Verify live tool discovery and author_script through the client.")
    else:
        print(json.dumps(result))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        # Never print Docker stderr, which may contain deployment-specific details.
        raise SystemExit("Catalog rollout failed: " + type(error).__name__) from None
