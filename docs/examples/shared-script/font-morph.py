# Ordinary Python executed inside WASI. Input contains two real native outline
# snapshots and a Kinetai template; no host font files are read by this script.
import copy
import hashlib
import json
import math


def contours(snapshot):
    result = []
    for path in snapshot['units'][0]['paths']:
        for command in path['commands']:
            if command[0] == 'M':
                result.append([])
            result[-1].append(command)
    return result


def samples(commands, count):
    points = []
    for command in commands:
        if command[0] == 'M':
            x, y = command[1:]
            points.append((x, y))
        elif command[0] == 'L':
            x, y = command[1:]
            points.append((x, y))
        elif command[0] == 'C':
            x0, y0 = x, y
            x1, y1, x2, y2, x, y = command[1:]
            for step in range(1, 17):
                t = step / 16
                a = 1-t
                points.append((a**3*x0+3*a*a*t*x1+3*a*t*t*x2+t**3*x,
                               a**3*y0+3*a*a*t*y1+3*a*t*t*y2+t**3*y))
    points.append(points[0])
    lengths = [0.0]
    for a, b in zip(points, points[1:]):
        lengths.append(lengths[-1] + math.hypot(b[0]-a[0], b[1]-a[1]))
    result = []
    segment = 0
    for i in range(count):
        distance = lengths[-1]*i/count
        while segment+1 < len(lengths)-1 and lengths[segment+1] < distance:
            segment += 1
        span = lengths[segment+1]-lengths[segment]
        t = (distance-lengths[segment])/span if span else 0
        a, b = points[segment:segment+2]
        result.append((a[0]+(b[0]-a[0])*t, a[1]+(b[1]-a[1])*t))
    # Same geometric anchor, consistent winding. Pairing contours remains an
    # explicit author decision below, not an automatic font correspondence solver.
    area = sum(a[0]*b[1]-b[0]*a[1] for a,b in zip(result,result[1:]+result[:1]))
    if area < 0:
        result.reverse()
    # Keep hole winding opposite to the outer contour in build().
    start = min(range(count), key=lambda i: result[i][1]+0.001*result[i][0])
    return result[start:]+result[:start]


def build(inputs):
    source, target = contours(inputs['gothic']), contours(inputs['mincho'])
    # Authored correspondence for this Noto Sans/Serif CJK JP 「あ」 fixture:
    # small hole, outer contour, large hole. Explicit pairs can be changed.
    pairs = [(0, 1, True), (1, 0, False), (2, 2, True)]
    if len(source) != 3 or len(target) != 3:
        raise ValueError('This authored map requires three contours in both inputs')
    matched = [(samples(source[a], 128), samples(target[b], 128), hole) for a,b,hole in pairs]
    document = copy.deepcopy(inputs['template'])
    document['version'] = 2
    basis = copy.deepcopy(document['clips'][0])
    document['clips'] = []
    ticks = 35280000
    fps, seconds = 30, 4
    document['fpsNumerator'], document['fpsDenominator'] = fps, 1
    document['durationTicks'] = str(ticks*seconds)
    digest = hashlib.sha256(json.dumps([inputs['gothic'],inputs['mincho']],sort_keys=True).encode()).hexdigest()
    for frame in range(fps*seconds):
        time = frame/fps
        p = (1-math.cos(time*math.tau/seconds))/2
        commands = []
        for left, right, hole in matched:
            points = [(a[0]+(b[0]-a[0])*p, a[1]+(b[1]-a[1])*p) for a,b in zip(left,right)]
            if hole:
                points.reverse()
            for i, (x,y) in enumerate(points):
                commands.append(['M' if i==0 else 'L', round(x,5), round(y+850,5)])
            commands.append(['Z'])
        # Exact original endpoint paths, not an approximate/crossfaded image.
        if frame in (0, fps*seconds//2):
            commands = []
            for contour in (source if frame==0 else target):
                for command in contour:
                    c = list(command)
                    for j in range(2,len(c),2): c[j] += 850
                    commands.append(c)
        clip = copy.deepcopy(basis)
        clip.update(id='10000000-0000-4000-8000-%012d'%(frame+1), text='あ', fontSize=180,
                    startTicks=str(frame*ticks//fps), durationTicks=str(ticks//fps),
                    x=230+30*math.cos(time), y=90+25*math.sin(time),
                    color=[0.2+0.7*p,0.8-0.45*p,1-0.25*p,1], strokeWidth=0,
                    shadowColor=[0,0,0,0], source=SOURCE, provenance='shared-script:authored-font-morph',
                    program={'version':1,'ops':[{'op':'rotate','degrees':8*math.sin(time)}]})
        clip['glyphs'] = {'version':1, 'source':{'song':'Native font outline snapshots',
            'style':'authored-gothic-mincho-map','sha256':digest,'license':'Noto CJK, SIL Open Font License 1.1; native outline snapshots'},
            'units':[{'occurrenceId':'cue0001-char0001','variantId':'g'+digest[:24],'character':'あ',
                'line':1,'column':1,'advance':1000,'paths':[{'id':'authored-contours','fill':[1,1,1,1],'commands':commands}]}]}
        document['clips'].append(clip)
    return document
