# Native Kinetai script: local outline twist + per-unit spiral travel.
# Positions in animate are reference pixels; deform coordinates are em units.
def animate(t, duration, i, n, seed):
    phase = t * 0.65 + i * 0.55
    radius = 50 + i * 8
    return {'x': cos(phase) * radius, 'y': sin(phase) * radius,
            'rotation': 12 * sin(phase), 'scaleX': 1 + 0.12*sin(t+i),
            'shearX': 0.12*cos(t)}

def deform(t, duration, i, n, seed, x, y):
    angle = 0.35 * sin(t * 1.2 + i * 0.4) * y
    return {'x': x*cos(angle) - y*sin(angle),
            'y': x*sin(angle) + y*cos(angle) + 0.08*sin(x*6+t)}
