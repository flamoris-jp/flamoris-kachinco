import base64

def build(inputs):
    image = inputs['image']
    raw = base64.b64decode(image['rgba'])
    frames = []
    for i in range(17):
        p = i/16
        table = bytes(round(v*(1-p)+(255-v)*p) for v in range(256))
        out = bytearray(raw)
        for channel in range(3):
            out[channel::4] = raw[channel::4].translate(table)
        frames.append({'rgba':base64.b64encode(out).decode('ascii')})
    return {'format':'kachinco-script-frames','version':1,
            'width':image['width'],'height':image['height'],
            'fpsNumerator':16,'fpsDenominator':1,'frames':frames}
