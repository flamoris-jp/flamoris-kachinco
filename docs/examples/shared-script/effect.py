import math

def build(inputs):
    # An ordinary loop builds editable native automation samples.
    values = [{'time':i/120, 'value':20*math.sin(i/120*math.tau)} for i in range(121)]
    return {'schemaVersion':1, 'id':inputs['effectId'], 'name':'Scripted wave', 'description':'Shared Python authoring',
        'version':1, 'apiVersion':'1', 'curves':[{'property':'Y','samples':values}],
        'defaults':{'intensity':1,'durationScale':1}, 'recipeSource':None, 'seed':inputs.get('seed',1)}
