#!/usr/bin/env python3
"""Validate through the actual Updater; real installation is disposable-CI only."""
import argparse
import hashlib
import json
import os
import pathlib
import secrets
import shutil
import socket
import subprocess
import tempfile
import time
import urllib.request
from string import Template
import uuid

from flamoris_updater_adapters.managed import Catalog, Manager, Start


def verify_pixel_program(container, projects):
    """Exercise the shipped WASI builder, native edit and real decoded export."""
    def cli(*arguments):
        result = subprocess.run(['docker', 'exec', container, '/app/kachinco', *map(str, arguments)],
                                check=True, capture_output=True, text=True, timeout=120)
        return json.loads(result.stdout)

    subprocess.run(['docker', 'exec', container, 'ffmpeg', '-v', 'error', '-f', 'lavfi',
                    '-i', 'testsrc2=s=32x32', '-frames:v', '1', '-threads', '1',
                    '/data/projects/pixel-source.png'], check=True, timeout=30)
    cli('project', 'new', '--duration', '0.1', '--output', '/data/projects/pixel-base.fkproj')
    cli('media', 'import', '/data/projects/pixel-base.fkproj', '--source', '/data/projects/pixel-source.png',
        '--output', '/data/projects/pixel-import.fkproj')
    project = cli('project', 'info', '/data/projects/pixel-import.fkproj')['project']['project']
    seq, asset = project['sequences'][0]['id'], project['assets'][0]['id']
    track, clip = str(uuid.uuid4()), str(uuid.uuid4())
    edits = {'commands': [dict(type='AddTrack', sequenceId=seq, trackId=track, name='Pixel', kind='Video'),
        dict(type='InsertClip', sequenceId=seq, trackId=track, clip=dict(id=clip, mediaAssetId=asset,
            startTicks='0', sourceInTicks='0', durationTicks='3528000', enabled=True,
            appearance=dict(transform=dict(x=0, y=0, scaleX=1, scaleY=1, rotationDegrees=0), opacity=1, blend='Normal'),
            audio=dict(gain=1, muted=False)))]}
    (projects / 'pixel-edits.json').write_text(json.dumps(edits))
    (projects / 'pixel-inputs.json').write_text('{}')
    (projects / 'pixel-source.py').write_text(
        'def build(inputs):\n'
        '    p = pixels()\n'
        '    uv = p.uv\n'
        '    wave = p.sin(uv.y * 18 + p.time * 2) * 0.02\n'
        '    return p.program(p.sample(p.rgba(uv.x + wave, uv.y, 0, 0)))\n')
    cli('edit', 'apply', '/data/projects/pixel-import.fkproj', '--commands', '/data/projects/pixel-edits.json',
        '--output', '/data/projects/pixel-insert.fkproj')
    cli('script', 'run', '--kind', 'pixel', '--source', '/data/projects/pixel-source.py',
        '--inputs', '/data/projects/pixel-inputs.json', '--output', '/data/projects/pixel-document.json')
    cli('script', 'apply', '/data/projects/pixel-insert.fkproj', '--document', '/data/projects/pixel-document.json',
        '--sequence', seq, '--clip', clip, '--output', '/data/projects/pixel-effect.fkproj')
    assert json.loads((projects / 'pixel-effect.fkproj').read_text())['schemaVersion'] == 11
    result = cli('export', '/data/projects/pixel-effect.fkproj', '--output', '/data/exports/pixel-acceptance.mp4',
                 '--encoder', 'cpu', '--warp-backend', 'cpu')
    stats = result['metrics']['composition']['pixelProgram']
    assert int(stats['cpuEvaluations']) == 3 and int(stats['gpuEvaluations']) == 0, stats


def verify(catalog_path, install=False):
    catalog = Catalog.model_validate_json(catalog_path.read_bytes())
    if len(catalog.recipes) != 1 or catalog.recipes[0].application_id != 'flamoris-kachinco-cli':
        raise ValueError('Expected one CLI release candidate')
    if install and (os.geteuid() != 0 or os.environ.get('GITHUB_ACTIONS') != 'true'):
        raise ValueError('Actual installation requires a disposable root CI runner')
    recipe = catalog.recipes[0]
    with tempfile.TemporaryDirectory(prefix='kachinco-updater-') as directory:
        root = pathlib.Path(directory)
        media = root / 'media'
        media.mkdir(mode=0o755)
        manager = Manager(root / 'state', root / 'apps')
        manager.catalog = lambda refresh=False: catalog
        manager.accept_catalog(catalog)

        def download(url, limit, destination, expected):
            source = catalog_path.parent / url.rsplit('/', 1)[1]
            if source.stat().st_size > limit:
                raise ValueError('Archive exceeds Updater limit')
            with source.open('rb') as stream:
                actual = 'sha256:' + hashlib.file_digest(stream, 'sha256').hexdigest()
            if actual != expected:
                raise ValueError('Archive digest mismatch')
            shutil.copyfile(source, destination)

        manager._download = download
        port = 8772
        if install:
            with socket.socket() as available:
                available.bind(('127.0.0.1', 0))
                port = available.getsockname()[1]
        values = dict(PORT=str(port), HUB_ENDPOINT='wss://127.0.0.1:9/desktop/kachinco-ci',
                      HUB_TOKEN=secrets.token_urlsafe(32), PERMISSION='edit', MEDIA_ROOT=str(media), ENCODER='cpu', DRM_RENDER_NODE='')
        # Existing installations retain only their recorded 0.1.5 settings.
        # Fresh-install default expansion must not conceal an upgrade-only failure.
        for template in recipe.generated.values():
            Template(template).substitute(values)
        job = manager.start('install', Start(application_id=recipe.application_id, release=recipe.release,
                            request_key='cli-repository-acceptance', settings=values))
        try:
            if not install:
                profile = manager._profile(recipe, job['job_id'])
                assert profile.applications[0].application_id == recipe.application_id
            else:
                manager.run_job(job['job_id'])
                recorded = manager.journal.get('managed_job', job['job_id'])
                assert recorded['phase'] == 'awaiting_setup', recorded
                manager.start_setup(recipe.application_id)
                completed = manager.complete(recipe.application_id)
                assert completed['phase'] == 'succeeded', completed
                project = root / 'apps' / recipe.application_id / 'projects/resident.fkproj'
                assert project.is_file()
                container = recipe.application['container_name']
                subprocess.run(['docker', 'exec', container, '/app/kachinco', 'project', 'new',
                                '--duration', '0.1', '--output', '/data/projects/acceptance.fkproj'], check=True, timeout=30)
                subprocess.run(['docker', 'exec', container, '/app/kachinco', 'export',
                                '/data/projects/acceptance.fkproj', '--output', '/data/exports/acceptance.mp4'], check=True, timeout=60)
                assert (root / 'apps' / recipe.application_id / 'exports/acceptance.mp4').is_file()
                verify_pixel_program(container, project.parent)
                # Opt-in workspace config uses exactly the same retained mounts.
                # This checks entrypoint wiring/UID/config persistence, not NAS acceptance.
                workspace_root = project.parent / 'workspace'
                workspace_root.mkdir(mode=0o750)
                os.chown(workspace_root, 10001, 10001)
                workspace_config = project.parent / 'workspace.json'

                def select(name):
                    workspace_config.write_text(json.dumps({'projectsRoot': '/data/projects/workspace', 'projectName': name,
                                                            'temporaryExportRoot': '/data/exports'}))
                    os.chmod(workspace_config, 0o644)
                    subprocess.run(['docker', 'restart', container], check=True, timeout=60)
                    deadline = time.monotonic() + 30
                    while time.monotonic() < deadline:
                        try:
                            with urllib.request.urlopen(f'http://127.0.0.1:{port}/healthz', timeout=2) as response:
                                if response.status == 200:
                                    return
                        except OSError:
                            pass
                        time.sleep(.2)
                    raise RuntimeError('Configured workspace did not become healthy')

                select('First')
                first = workspace_root / 'First/project.fkproj'
                saved = first.read_bytes()
                select('Second')
                assert (workspace_root / 'Second/project.fkproj').is_file()
                select('First')
                assert first.read_bytes() == saved
                assert project.is_file()  # legacy project was not migrated or reset
        finally:
            if install:
                subprocess.run(['docker', 'rm', '--force', recipe.application['container_name']], check=False,
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
    print(json.dumps(dict(catalog_validated=True, installation_performed=install, hub_connection_verified=False)))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('catalog', type=pathlib.Path)
    parser.add_argument('--install', action='store_true')
    options = parser.parse_args()
    verify(options.catalog, options.install)
