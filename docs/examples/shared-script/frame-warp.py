def build(inputs):
    # Run with author_script domain="data"; then apply result using the existing
    # guarded SetClipFrameWarp command. IDs address ordinary imported images.
    return {
        'depthAssetId': inputs.get('depthAssetId'),
        'maskAssetId': inputs.get('maskAssetId'),
        'depthOrigin': 0.5,
        'depthX': 0.025 if inputs.get('depthAssetId') else 0.0,
        'depthY': 0.0,
        'localX': inputs.get('strength', 0.005),
        'localY': 0.008,
        'spatialX': 0.0,
        'spatialY': 1.0,
        'frequencyHz': inputs.get('speed', 0.5),
        'phaseTurns': 0.0,
    }
