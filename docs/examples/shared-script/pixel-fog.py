def build(inputs):
    p = pixels()
    uv = p.uv * 12 + p.rgba(p.time * 0.4, p.time * 0.2, 0, 0)
    cell, f = p.floor(uv), p.fract(uv)
    f = f * f * (3 - 2 * f)
    top = p.mix(p.noise(cell), p.noise(cell + p.rgba(1, 0, 0, 0)), f.x)
    bottom = p.mix(p.noise(cell + p.rgba(0, 1, 0, 0)),
                   p.noise(cell + p.rgba(1, 1, 0, 0)), f.x)
    fog = p.mix(top, bottom, f.y) * p.smoothstep(0.3, 1, p.uv.y) * 0.7
    return p.program(p.mix(p.sample(p.uv), p.rgba(0.8, 0.85, 0.9, 1), fog))
