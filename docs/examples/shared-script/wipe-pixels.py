# Same build(inputs) entry and WASI runner as text and ordinary effects.
import base64
import math

def build(inputs):
    a, b = inputs['a'], inputs['b']
    w, h = a['width'], a['height']
    if (b['width'], b['height']) != (w,h):
        raise ValueError('Match source snapshot dimensions explicitly')
    left, right = base64.b64decode(a['rgba']), base64.b64decode(b['rgba'])
    frames = []
    for i in range(17):
        p = i/16
        out = bytearray(left)
        for y in range(h):
            edge = int(w*(p+0.07*math.sin(y*0.06+p*math.tau)*math.sin(p*math.pi)))
            edge = max(0,min(w,edge))
            start = y*w*4
            out[start:start+edge*4] = right[start:start+edge*4]
        frames.append({'rgba':base64.b64encode(out).decode('ascii')})
    return {'format':'kachinco-script-frames','version':1,'width':w,'height':h,
            'fpsNumerator':16,'fpsDenominator':1,'frames':frames}
