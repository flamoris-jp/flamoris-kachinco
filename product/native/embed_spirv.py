"""Embed only a build-compiled repository compute shader; never accepts user shaders."""
import pathlib, struct, sys
data = pathlib.Path(sys.argv[1]).read_bytes()
if len(data) % 4 or data[:4] != b'\x03\x02\x23\x07':
    raise SystemExit('Invalid build SPIR-V')
name = sys.argv[3] if len(sys.argv) > 3 else 'warp_spirv'
if name not in ('warp_spirv', 'pixel_spirv'): raise SystemExit('Unknown repository shader')
words = struct.unpack('<' + 'I' * (len(data) // 4), data)
pathlib.Path(sys.argv[2]).write_text('#pragma once\n#include <cstdint>\nstatic constexpr uint32_t ' + name + '[]={' + ','.join(hex(x) for x in words) + '};\n')
