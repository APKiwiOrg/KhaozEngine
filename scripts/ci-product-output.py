#!/usr/bin/env python3
"""Archive the compiled tests of every Product CI part, and unpack one archive in the part that runs it."""
import argparse
import json
import os
from pathlib import Path
import subprocess

OUTPUT = Path('bin/Release/net10.0')


def describe(part, total, projects):
    return {'commit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(),
            'run': os.environ['GITHUB_RUN_ID'], 'part': part, 'total': total, 'projects': sorted(projects),
            # Tests find their fixtures through CallerFilePath, which keeps the path of the compile.
            'workspace': str(Path.cwd())}


def output_folders(projects):
    folders = {project: Path(project).parent / OUTPUT for project in sorted(projects)}
    if missing := [project for project, folder in folders.items() if not (folder / f'{Path(project).stem}.dll').is_file()]:
        raise ValueError(f'No compiled Release output of {", ".join(missing)}')
    return [str(folder) for folder in folders.values()]


def pipe(source, sink):
    with subprocess.Popen(source, stdout=subprocess.PIPE) as producer:
        consumer = subprocess.run(sink, stdin=producer.stdout)
        producer.stdout.close()
    if producer.returncode or consumer.returncode:
        raise ValueError(f'{source[0]} exited with {producer.returncode} and {sink[0]} with {consumer.returncode}')


def files(folder, part):
    return folder / f'part-{part}.json', folder / f'part-{part}.tar.zst'


def pack(selection, folder):
    folder.mkdir(parents=True)
    parts = selection['test_part_roots']
    for part, projects in enumerate(parts, 1):
        manifest, archive = files(folder, part)
        pipe(['tar', '-cf', '-', *output_folders(projects)], ['zstd', '-q', '-T0', '--long=27', '-o', archive])
        manifest.write_text(json.dumps(describe(part, len(parts), projects), indent=2) + '\n')
        print(f'Part {part} of {len(parts)}: {len(projects)} projects, {archive.stat().st_size} bytes')


def unpack(selection, folder, part):
    manifest, archive = files(folder, part)
    packed, expected = json.loads(manifest.read_text()), describe(part, len(selection['test_parts']), selection['test_roots'])
    if packed != expected:
        wrong = sorted(key for key in packed.keys() | expected.keys() if packed.get(key) != expected.get(key))
        raise ValueError(f'The archive is not the output of this part. It differs in {", ".join(wrong)}')
    pipe(['zstd', '-q', '--long=27', '-dc', archive], ['tar', '-xf', '-'])
    output_folders(selection['test_roots'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--part', type=int, help='Unpack the archive of this part instead of packing every part')
    parser.add_argument('selection', type=Path, help='The plan that scripts/ci-product-build.py wrote for this job')
    parser.add_argument('folder', type=Path)
    args = parser.parse_args()
    try:
        selection = json.loads(args.selection.read_text())
        if args.part is None:
            pack(selection, args.folder)
        else:
            unpack(selection, args.folder, args.part)
    except (KeyError, OSError, subprocess.CalledProcessError, ValueError) as error:
        parser.exit(1, f'{error}\n')


if __name__ == '__main__':
    main()
