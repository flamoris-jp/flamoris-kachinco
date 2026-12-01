def build(inputs):
    p = pixels()
    color = 0
    for y in range(-1, 2):
        for x in range(-1, 2):
            offset = p.rgba(x / p.size.x, y / p.size.y, 0, 0)
            color = color + p.sample(p.uv + offset)
    return p.program(color / 9)
