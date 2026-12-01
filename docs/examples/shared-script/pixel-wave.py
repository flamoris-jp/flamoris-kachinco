def build(inputs):
    p = pixels()
    uv = p.uv
    offset = p.sin(uv.y * 18 + p.time * 2) * 0.015
    return p.program(p.sample(p.rgba(uv.x + offset, uv.y, 0, 0)))
