"""Compiler/native pixel conformance; numeric fixtures only, no media in Git."""
import argparse
import copy
import ctypes as c
import importlib.util
import json
import os
from pathlib import Path
import random

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('pixel_api', ROOT / 'product/Kachinco.Infrastructure/Scripting/pixel_api.py')
api = importlib.util.module_from_spec(spec)
spec.loader.exec_module(api)


def fixture(path):
    source = path.read_text()
    namespace = {'pixels': lambda: api.Pixels(source, 138)}
    exec(compile(source, str(path), 'exec'), namespace)
    return namespace['build']({})


def main(library):
    lib = c.CDLL(library)
    ptr = c.c_void_p
    lib.kn_pixel_program_create.argtypes = [c.c_char_p, c.c_uint32, c.POINTER(ptr)]
    lib.kn_pixel_program_destroy.argtypes = [ptr]
    lib.kn_frame_warp_gpu_create.argtypes = [c.c_uint64, c.c_int32, c.POINTER(ptr)]
    lib.kn_frame_warp_gpu_destroy.argtypes = [ptr]
    lib.kn_frame_warp_gpu_device.argtypes = [ptr]
    lib.kn_frame_warp_gpu_device.restype = c.c_char_p
    lib.kn_pixel_program_rows.argtypes = [ptr, ptr, ptr, ptr, ptr, c.c_uint32, c.c_int32, c.c_int32, c.c_int64, c.c_int32, c.c_int32]
    lib.kn_pixel_program_gpu_render.argtypes = [ptr, ptr, ptr, ptr, ptr, c.c_uint32, c.c_int32, c.c_int32, c.c_int64, ptr]
    gpu = ptr()
    status = lib.kn_frame_warp_gpu_create(256 * 1024 * 1024, 1, c.byref(gpu))
    if status and os.environ.get('KACHINCO_REQUIRE_WARP_GPU_TESTS'):
        raise AssertionError('Software compute is required: ' + str(status))
    if not status:
        print('Pixel correctness device:', lib.kn_frame_warp_gpu_device(gpu).decode(), '(software only)')

    def create(document, valid=True):
        data = document if isinstance(document, bytes) else json.dumps(document).encode()
        p = ptr()
        status = lib.kn_pixel_program_create(data, len(data), c.byref(p))
        assert (status == 0) == valid, (status, data[:200])
        if not valid: assert not p
        return p

    examples = [fixture(p) for p in sorted((ROOT / 'docs/examples/shared-script').glob('pixel-*.py'))]
    p = api.Pixels('identity', 1)
    examples.append(p.program(p.sample(p.uv)))
    p = api.Pixels('all arithmetic', 1)
    color = p.clamp(p.abs(p.cos(p.uv) - p.sin(p.time)) / 2)
    color = p.select(p.step(0.5, p.uv.x), p.sqrt(color), p.maximum(p.minimum(color, 0.8), 0.1))
    examples.append(p.program(p.rgba(color.r, color.g, color.b, 1)))
    p = api.Pixels('auxiliary', 1)
    examples.append(p.program(p.mix(p.sample(p.uv), p.sample(p.uv, 1), 0.25), ['12345678-1234-4234-8234-123456789abc']))
    last = copy.deepcopy(examples[0]); last["seed"] = 4294967295; examples.append(last)
    maximum = 0
    try:
        for w, h in [(31, 17), (64, 32)]:
            size = w * h * 4
            source = (c.c_ubyte * size)(*random.Random(w).randbytes(size))
            extra = (c.c_ubyte * size)(*random.Random(h).randbytes(size))
            cpu, actual = (c.c_ubyte * size)(), (c.c_ubyte * size)()
            for document in examples:
                program = create(document)
                try:
                    for tick in [0, 17640000, 70560000]:
                        one = extra if document['inputs'] else None
                        assert lib.kn_pixel_program_rows(program, cpu, source, one, None, size, w, h, tick, 0, h) == 0
                        if gpu:
                            assert lib.kn_pixel_program_gpu_render(gpu, program, source, one, None, size, w, h, tick, actual) == 0
                            error = max(abs(a - b) for a, b in zip(cpu, actual))
                            maximum = max(maximum, error)
                            assert error <= 2, (document['source'][:50], w, tick, error)
                            repeated = bytes(actual)
                            assert lib.kn_pixel_program_gpu_render(gpu, program, source, one, None, size, w, h, tick, actual) == 0
                            assert bytes(actual) == repeated
                finally:
                    lib.kn_pixel_program_destroy(program)
        for edit in [lambda d: d.update(version=2), lambda d: d.update(version=1.0), lambda d: d['code'][0].__setitem__(0, 100),
                     lambda d: d.update(output=10000), lambda d: d.update(extra=True),
                     lambda d: d['code'].append([7, 999, 999, 0, 0, 0, 0, 0]),
                     lambda d: d.update(code=d['code'] * 129)]:
            bad = copy.deepcopy(examples[0]); edit(bad); create(bad, False)
        create(b'{"format":"kachinco-pixel","format":"kachinco-pixel"}', False)
        for p in [api.Pixels()]:
            try: bool(p.uv); raise AssertionError('Symbolic Python branching accepted')
            except TypeError: pass
        print('Pixel compiler/parity/input/repeat/invalid checks passed; maximum channel error:', maximum)
    finally:
        lib.kn_frame_warp_gpu_destroy(gpu)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--native-library', required=True)
    main(parser.parse_args().native_library)
