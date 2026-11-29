# Trusted host. Supplied source is passed as data into WASI, never evaluated here.
import sys
import json
import os
from pathlib import Path

runtime = Path(sys.argv[1]).resolve()
# Only the hash-verified, product-owned Wasmtime wheel is imported.
sys.path.insert(0, str(runtime / 'host'))
import wasmtime

if sys.platform != 'win32':
    import resource
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    resource.setrlimit(resource.RLIMIT_CPU, (25, 25))
    resource.setrlimit(resource.RLIMIT_FSIZE, (268435456, 268435456))

payload = sys.stdin.buffer.read(68 * 1024 * 1024 + 1)
if len(payload) > 68 * 1024 * 1024:
    raise ValueError('script request size limit')
request = json.loads(payload)
config = wasmtime.Config()
config.consume_fuel = True
config.parallel_compilation = False
config.cranelift_opt_level = "none"
config.cranelift_nan_canonicalization = True
engine = wasmtime.Engine(config)
module = wasmtime.Module.from_file(engine, str(runtime / 'python/python.wasm'))
store = wasmtime.Store(engine)
store.set_limits(memory_size=256 * 1024 * 1024, table_elements=100000, instances=1, tables=2, memories=1)
store.set_fuel(request["fuel"])
linker = wasmtime.Linker(engine)
linker.define_wasi()
linker.allow_shadowing = True
# Bound/seed OS-like imports in the guest. Host wall time and entropy are not
# visible; authoring time/seed must be explicit input data.
seed = (request['seed'] & 0xffffffff) or 0x9e3779b9
random_bytes = 0

def random_get(caller, address, length):
    global seed, random_bytes
    if address < 0 or length < 0 or length > 16384 or random_bytes + length > 1048576:
        return 28
    random_bytes += length
    out = bytearray()
    for _ in range(length):
        seed ^= (seed << 13) & 0xffffffff
        seed ^= seed >> 17
        seed ^= (seed << 5) & 0xffffffff
        seed &= 0xffffffff
        out.append(seed & 255)
    caller.get('memory').write(caller, out, address)
    return 0

def clock_time_get(caller, clock, precision, address):
    if address < 0: return 21
    caller.get('memory').write(caller, (0).to_bytes(8, 'little'), address)
    return 0

for name, types, callback in [('random_get', [wasmtime.ValType.i32(), wasmtime.ValType.i32()], random_get),
        ('clock_time_get', [wasmtime.ValType.i32(), wasmtime.ValType.i64(), wasmtime.ValType.i32()], clock_time_get)]:
    linker.define_func('wasi_snapshot_preview1', name, wasmtime.FuncType(types, [wasmtime.ValType.i32()]), callback, access_caller=True)
# Prevent a WASI sleep/poll from waiting inside a host call beyond guest fuel.
linker.define_func('wasi_snapshot_preview1', 'poll_oneoff', wasmtime.FuncType([wasmtime.ValType.i32()]*4, [wasmtime.ValType.i32()]), lambda a,b,c,d: 58)

output = bytearray()
errors = bytearray()
overflow = False

def capture(target, limit):
    def write(data):
        global overflow
        if len(target) + len(data) > limit:
            overflow = True
            return -1
        target.extend(data)
        return len(data)
    return write

# The parent creates these two bounded, trusted input files in a private job dir.
job = Path(sys.argv[2]).resolve()
wasi = wasmtime.WasiConfig()
wasi.argv = ['python', '-I', '-S', '/bootstrap/guest.py']
wasi.preopen_dir(str(runtime / 'python'), '/usr/local', False)
wasi.preopen_dir(str(job / 'bootstrap'), '/bootstrap', False)
wasi.stdin_file = str(job / 'request.json')
wasi.stdout_custom = capture(output, 64 * 1024 * 1024)
wasi.stderr_custom = capture(errors, 32768)
store.set_wasi(wasi)
try:
    try:
        instance = linker.instantiate(store, module)
        instance.exports(store)['_start'](store)
    except wasmtime.ExitTrap as error:
        if error.code:
            raise ValueError('guest failed: ' + errors.decode('utf-8', 'replace')[-4096:]) from None
    except wasmtime.Trap as error:
        raise ValueError('guest trapped: ' + str(error) + '; ' + errors.decode('utf-8', 'replace')[-2048:]) from None
    if overflow:
        raise ValueError('guest output limit')
    # Reject malformed output even if the guest changed its own bootstrap.
    json.loads(output)
finally:
    # Release WASI stream callbacks while the host interpreter is still alive.
    # Relying on Python module finalization races Wasmtime's async stream drops.
    store.close()
    linker.close()
    module.close()
    engine.close()
sys.stdout.buffer.write(output)
