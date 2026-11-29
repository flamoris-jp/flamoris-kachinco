"""Install hash-pinned WASI dependencies; never executes downloaded Python source."""
import hashlib
import json
import os
from pathlib import Path
import platform
import sys
import urllib.request
import zipfile
import io

if platform.machine().lower() not in ('amd64', 'x86_64') or sys.platform not in ('linux','win32'):
    raise SystemExit('script runtime currently packages Windows/Linux x64 only')
root = Path(sys.argv[1]).resolve()
if root.exists():
    raise SystemExit('destination must be new')
lock_path = Path(sys.argv[2]) if len(sys.argv)>2 else Path(__file__).resolve().parents[1] / 'Kachinco.Infrastructure/Scripting/runtime-lock.json'
lock = json.loads(lock_path.read_text())
root.mkdir(parents=True)
try:
    host = next(x for x in lock['host'] if ('win_amd64' if sys.platform == 'win32' else 'manylinux1_x86_64') in x['file'])
    for asset, name in [(lock['python'], 'python'), (host, 'host')]:
        with urllib.request.urlopen(asset['url'], timeout=60) as response:
            data = response.read(40*1024*1024+1)
        if len(data)>40*1024*1024 or hashlib.sha256(data).hexdigest()!=asset['sha256']:
            raise ValueError('dependency hash/size mismatch')
        target = root/name;target.mkdir()
        total = 0
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            for item in archive.infolist():
                path = Path(item.filename)
                if path.is_absolute() or '..' in path.parts or '\\' in item.filename or ':' in item.filename or (item.external_attr>>16)&0o170000==0o120000:
                    raise ValueError('dependency archive path')
                total += item.file_size
                if total>128*1024*1024:
                    raise ValueError('dependency unpacked limit')
                archive.extract(item,target)
    files = {str(p.relative_to(root)).replace('\\','/'):hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(root.rglob('*')) if p.is_file()}
    (root/'runtime-manifest.json').write_text(json.dumps({'version':1,'python':'3.15.2-wasi-sdk33','wasmtime':'51.0.0','files':files},sort_keys=True,indent=2)+'\n')
except BaseException:
    import shutil
    shutil.rmtree(root)
    raise
print(json.dumps({'installed':str(root),'files':len(files)}))
