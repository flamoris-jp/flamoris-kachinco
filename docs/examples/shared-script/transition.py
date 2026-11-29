
def build(inputs):
    def side(name, incoming):
        points = []
        for i in range(121):
            t = i/120
            p = t*t*(3-2*t)
            points.append({'time':t, 'value':p if incoming else 1-p})
        return {'schemaVersion':1,'id':inputs[name+'Id'],'name':name,'description':'Scripted smooth transition',
            'version':1,'apiVersion':'1','curves':[{'property':'Opacity','samples':points}],
            'defaults':{'intensity':1,'durationScale':1},'recipeSource':None,'seed':inputs.get('seed',1)}
    return {'outgoing':side('outgoing',False),'incoming':side('incoming',True)}
