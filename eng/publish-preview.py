#!/usr/bin/env python3
"""Publish a numbered local macOS ARM64 preview without changing the stable version."""
from datetime import date
import os
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]


def reserve(state, day):
    # Atomic reservations survive dist cleanup, concurrent publishers and a failed build.
    folder = state / day.strftime('%Y%m%d')
    folder.mkdir(parents=True, exist_ok=True)
    for sequence in range(1, 1000):
        serial = f'{folder.name}{sequence:03d}'
        try:
            (folder / serial).touch(exist_ok=False)
        except FileExistsError:
            continue
        return serial
    raise RuntimeError('All 999 preview numbers for today have been used')


def main():
    base = ElementTree.parse(ROOT / 'Directory.Build.props').findtext('./PropertyGroup/Version')
    state = Path(os.getenv('XDG_STATE_HOME') or Path.home() / '.local/state') / 'crafto/previews'
    version = f'{base}-preview.{reserve(state, date.today())}'
    output = ROOT / 'dist' / version
    output.mkdir(parents=True, exist_ok=False)
    archive = output / f'Crafto-{version}-aot-osx-arm64.tar.xz'
    print(version, flush=True)
    with tempfile.TemporaryDirectory(prefix='crafto-preview-') as temp:
        publish = Path(temp) / 'publish'
        build = Path(temp) / 'build'
        subprocess.run(['dotnet', 'publish', 'src/Crafto.Desktop', '-c', 'Release', '-r', 'osx-arm64',
                        '-p:PublishAot=true', f'-p:Version={version}', '--disable-build-servers',
                        '--artifacts-path', build, '-o', publish], cwd=ROOT, check=True)
        subprocess.run(['python3', '-I', 'eng/verify-ui-dependencies.py', '--artifacts', build / 'obj',
                        '--artifacts', publish], cwd=ROOT, check=True)
        subprocess.run(['bash', 'eng/package-osx-arm64.sh', publish, archive], cwd=ROOT, check=True)


if __name__ == '__main__':
    main()
