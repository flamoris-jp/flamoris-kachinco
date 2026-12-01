"""Product-owned symbolic pixel builder, imported only inside the WASI guest.

Python authors a finite numeric program. The native host independently validates
every opcode, operand, input reference and budget before saving or rendering it.
"""
import math


class Expression:
    def __init__(self, owner, register):
        self.owner, self.register = owner, register

    def __bool__(self):
        raise TypeError('Pixel expressions are evaluated per pixel; use pixels.select or pixels.step.')

    def __add__(self, other): return self.owner.binary(7, self, other)
    def __radd__(self, other): return self.owner.binary(7, other, self)
    def __sub__(self, other): return self.owner.binary(8, self, other)
    def __rsub__(self, other): return self.owner.binary(8, other, self)
    def __mul__(self, other): return self.owner.binary(9, self, other)
    def __rmul__(self, other): return self.owner.binary(9, other, self)
    def __truediv__(self, other): return self.owner.binary(10, self, other)
    def __rtruediv__(self, other): return self.owner.binary(10, other, self)
    def __neg__(self): return self.owner.unary(19, self)

    def __pow__(self, exponent):
        if type(exponent) is not int or not 0 <= exponent <= 8:
            raise ValueError('Use a constant integer exponent from 0 to 8.')
        result = self.owner.value(1)
        for _ in range(exponent): result = result * self
        return result

    def __getitem__(self, channel):
        if type(channel) is not int or not 0 <= channel <= 3:
            raise ValueError('RGBA channel must be 0, 1, 2 or 3.')
        return self.owner.emit(5, self.register, channel)

    def __getattr__(self, name):
        if name in ('x', 'r'): return self[0]
        if name in ('y', 'g'): return self[1]
        if name in ('z', 'b'): return self[2]
        if name in ('w', 'a'): return self[3]
        raise AttributeError(name)


class Pixels:
    def __init__(self, source='', seed=1):
        self.source, self.seed = source, seed
        self.code, self.cache = [], {}

    def emit(self, op, a=0, b=0, c=0, d=0, e=0, f=0, g=0):
        key = (op, a, b, c, d, e, f, g)
        if key not in self.cache:
            if len(self.code) >= 128:
                raise ValueError('Pixel instruction limit: 128. Reuse expressions or use fewer taps.')
            self.cache[key] = len(self.code)
            self.code.append(list(key))
        return Expression(self, self.cache[key])

    def value(self, value):
        if isinstance(value, Expression):
            if value.owner is not self:
                raise ValueError('Expressions must belong to the same pixel program.')
            return value
        if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > 16384:
            raise ValueError('Pixel constants must be finite and within [-16384, 16384].')
        return self.emit(0, 0, 0, 0, float(value), float(value), float(value), float(value))

    @property
    def uv(self): return self.emit(1)
    @property
    def time(self): return self.emit(2)
    @property
    def size(self): return self.emit(3)

    def rgba(self, red, green, blue, alpha=1):
        r, g, b, a = [self.value(v).register for v in (red, green, blue, alpha)]
        return self.emit(6, r, g, b, a)

    def sample(self, uv, image=0):
        if type(image) is not int or not 0 <= image <= 2:
            raise ValueError('Image slot is 0 (source), 1 or 2 (registered inputs).')
        return self.emit(4, self.value(uv).register, image)

    def unary(self, op, x): return self.emit(op, self.value(x).register)
    def binary(self, op, x, y): return self.emit(op, self.value(x).register, self.value(y).register)
    def minimum(self, x, y): return self.binary(11, x, y)
    def maximum(self, x, y): return self.binary(12, x, y)
    def sin(self, x): return self.unary(13, x)
    def cos(self, x): return self.unary(14, x)
    def floor(self, x): return self.unary(15, x)
    def abs(self, x): return self.unary(16, x)
    def sqrt(self, x): return self.unary(17, x)
    def noise(self, uv): return self.unary(18, uv)
    def fract(self, x): return self.unary(20, x)
    def step(self, edge, value): return self.binary(21, edge, value)
    def clamp(self, x, low=0, high=1): return self.minimum(self.maximum(x, low), high)
    def mix(self, x, y, weight): return self.value(x) + (self.value(y) - x) * weight
    def select(self, condition, yes, no):
        return self.emit(22, self.value(condition).register, self.value(yes).register, self.value(no).register)
    def smoothstep(self, low, high, value):
        t = self.clamp((self.value(value) - low) / (self.value(high) - low))
        return t * t * (3 - 2 * t)

    def program(self, color, inputs=()):
        color = self.value(color)
        if len(inputs) > 2:
            raise ValueError('At most two registered Image inputs are allowed.')
        return {'format': 'kachinco-pixel', 'version': 1, 'source': self.source,
                'seed': self.seed, 'inputs': list(inputs), 'code': self.code,
                'output': color.register}
