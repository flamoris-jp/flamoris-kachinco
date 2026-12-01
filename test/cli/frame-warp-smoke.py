#!/usr/bin/env python3
"""Manual CPU/full-HD acceptance for #138; generate all media outside Git.

Usage: python test/cli/frame-warp-smoke.py /path/to/kachinco [new-output-folder] [cpu|gpu|auto]
No Pillow/numpy or AI model is required. Outputs are synthetic test fixtures.
"""
import hashlib
import json
import pathlib
import platform
import resource
import subprocess
import sys
import tempfile
import time
import uuid


def main(binary, root, warp_backend="cpu"):
    width, height, seconds = 1920, 1080, 3
    root.mkdir(parents=True, exist_ok=False)

    def process(command, **kwargs):
        return subprocess.run(list(map(str, command)), check=True, capture_output=True, timeout=180, **kwargs)

    def run(*args):
        return json.loads(process([binary, *args], text=True).stdout)

    def media(*args):
        return process(["ffmpeg", "-v", "error", *args])

    def raw(path, tick=None):
        seek = [] if tick is None else ["-ss", str(tick)]
        return media(*seek, "-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1").stdout

    media("-f", "lavfi", "-i", f"testsrc2=s={width}x{height}", "-frames:v", "1", "-threads", "1", root / "source.png")
    for name, row in [("depth", bytes(round(x * 255 / (width - 1)) for x in range(width))),
                      ("mask", bytes(width // 2) + bytes([255]) * (width - width // 2))]:
        pgm = root / (name + ".pgm")
        pgm.write_bytes(f"P5\n{width} {height}\n255\n".encode() + row * height)
        media("-i", pgm, "-frames:v", "1", "-threads", "1", root / (name + ".png"))
    previous = root / "0.fkproj"
    run("project", "new", "--output", previous, "--duration", seconds)
    for i, name in enumerate(["source", "depth", "mask"], 1):
        destination = root / f"{i}.fkproj"
        run("media", "import", previous, "--source", root / (name + ".png"), "--output", destination)
        previous = destination
    p = run("project", "info", previous)["project"]["project"]
    assets = {pathlib.Path(a["sourcePath"]).stem: a["id"] for a in p["assets"]}
    sequence = p["sequences"][0]["id"]
    track, clip = str(uuid.uuid4()), str(uuid.uuid4())
    warp = dict(depthAssetId=assets["depth"], maskAssetId=assets["mask"], depthOrigin=.5,
                depthX=.025, depthY=0, localX=.005, localY=.008, spatialX=0, spatialY=1,
                frequencyHz=.5, phaseTurns=0)
    commands = {"commands": [
        dict(type="AddTrack", sequenceId=sequence, trackId=track, name="V1", kind="Video"),
        dict(type="InsertClip", sequenceId=sequence, trackId=track,
             clip=dict(id=clip, mediaAssetId=assets["source"], startTicks="0", sourceInTicks="0",
                       durationTicks=str(seconds * 35280000), enabled=True,
                       appearance=dict(transform=dict(x=0, y=0, scaleX=1, scaleY=1, rotationDegrees=0), opacity=1, blend="Normal"),
                       audio=dict(gain=1, muted=False))),
        dict(type="SetClipFrameWarp", sequenceId=sequence, clipId=clip, frameWarp=warp)]}
    command_file = root / "edits.json"
    command_file.write_text(json.dumps(commands))
    edited = root / "warped.fkproj"
    run("edit", "apply", previous, "--commands", command_file, "--output", edited)
    assert json.loads(edited.read_text())["schemaVersion"] == 10
    assert edited.stat().st_size < 16384, "Descriptor should not contain RGBA frame packs"
    assert run("project", "validate", edited)["valid"]
    before = edited.read_bytes()
    for tick in [0, .5, 1.5]:
        run("render", "frame", edited, "--time", tick, "--output", root / f"preview-{tick}.png", "--warp-backend", warp_backend)
    original, preview = raw(root / "source.png"), raw(root / "preview-0.5.png")
    assert original != preview, "Warp must change the selected area"
    for row in range(height):
        offset = row * width * 4
        assert original[offset:offset + width * 2] == preview[offset:offset + width * 2], "Pixels outside mask changed"
    started = time.monotonic()
    exported = run("export", edited, "--output", root / "warp.mp4", "--encoder", "cpu", "--warp-backend", warp_backend)
    elapsed = time.monotonic() - started
    warp_stats = exported["metrics"]["composition"]["warp"]
    if warp_backend == "gpu":
        assert int(warp_stats["gpuEvaluations"]) == seconds * 30 and warp_stats["activeBackend"] != "CPU"
        assert not warp_stats["fallbackReason"]
    if warp_backend == "cpu":
        assert int(warp_stats["cpuEvaluations"]) == seconds * 30 and int(warp_stats["gpuEvaluations"]) == 0
    assert edited.read_bytes() == before, "Rendering must not edit the project"
    probe = json.loads(process(["ffprobe", "-v", "error", "-count_frames", "-show_entries",
                               "stream=codec_name,width,height,nb_read_frames", "-of", "json", root / "warp.mp4"], text=True).stdout)
    video = next(s for s in probe["streams"] if s["codec_name"] == "h264")
    assert (video["width"], video["height"], int(video["nb_read_frames"])) == (width, height, seconds * 30)
    decoded = raw(root / "warp.mp4", .5)
    mae = sum(abs(a - b) for i, (a, b) in enumerate(zip(preview, decoded)) if i % 4 != 3) / (width * height * 3)
    assert mae < 8, f"Export differs from preview: RGB MAE {mae}"
    evidence = dict(canvas=[width, height], frames=seconds * 30, seconds=seconds, exportWallSeconds=elapsed,
                    previewExportRgbMae=mae, projectBytes=edited.stat().st_size,
                    sourceSha256=hashlib.sha256((root / "source.png").read_bytes()).hexdigest(),
                    cpu=platform.processor(), platform=platform.platform(), backend=warp_stats["activeBackend"] + " warp / CPU composition / libx264",
                    warpDevice=warp_stats["deviceName"], requestedWarpBackend=warp_backend,
                    peakReapedChildRssKiB=resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss,
                    memoryNote="Maximum individual reaped child RSS, not simultaneous process-tree memory.",
                    export=exported)
    (root / "evidence.json").write_text(json.dumps(evidence, indent=2))
    print(json.dumps(evidence, indent=2))


if __name__ == "__main__":
    executable = pathlib.Path(sys.argv[1]).resolve()
    if len(sys.argv) > 2:
        main(executable, pathlib.Path(sys.argv[2]).resolve(), sys.argv[3] if len(sys.argv) > 3 else "cpu")
    else:
        with tempfile.TemporaryDirectory(prefix="kachinco-warp-") as temporary:
            main(executable, pathlib.Path(temporary) / "shot")
