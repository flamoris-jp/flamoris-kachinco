# Trusted bootstrap, executed only by the pinned WASI CPython, never host Python.
import sys
import json
import io
import contextlib

request = json.load(sys.stdin)
# Output is a data-only transport. Guest code cannot cross the WASM boundary by
# recovering builtins or changing this bootstrap; host validation is authoritative.
namespace = {'__name__': '__authoring__', 'SOURCE': request['source'], 'SEED': request['seed']}
if request.get('domain') == 'pixel':
    sys.path.insert(0, '/bootstrap')
    from pixel_api import Pixels
    namespace['pixels'] = lambda: Pixels(request['source'], request['seed'])
logs = io.StringIO()
with contextlib.redirect_stdout(logs):
    exec(compile(request['source'], '<authoring>', 'exec'), namespace)
    result = namespace['build'](request['inputs'])
sys.stdout.write(json.dumps(result, ensure_ascii=True, allow_nan=False, separators=(',', ':')))
