#!/usr/bin/env python3
"""Archive the compiled tests of a Product CI run once, and unpack what one job of the run reads."""
import argparse
import json
import os
from pathlib import Path
import subprocess
from zipfile import ZIP_DEFLATED, ZipFile

OUTPUT = Path('bin/Release/net10.0')
PACKAGES = 'packages'


def this_run(selection):
    return {'commit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip(),
            'run': os.environ['GITHUB_RUN_ID'], 'parts': len(selection['test_part_roots']),
            # Tests find their fixtures through CallerFilePath, which keeps the path of the compile.
            'workspace': str(Path.cwd())}


def planned_archives(selection):
    """The manifest of one archive per test part, and of one with the outputs that only Linux x64 product reads."""
    parts = selection['test_part_roots']
    archives = {f'part-{number}': projects for number, projects in enumerate(parts, 1)}
    if rest := set(selection['output_roots']).difference(*parts):
        archives['product'] = rest
    run = this_run(selection)
    return {name: {**run, 'archive': name, 'projects': sorted(projects)} for name, projects in archives.items()}


def package_assemblies(selection):
    """The own assembly of every compiled project that no job runs. The checks of the package boundary read them."""
    run = set(selection['output_roots']).union(*selection['test_part_roots'])
    assemblies = []
    for project in map(Path, subprocess.check_output(['git', 'ls-files', '*.csproj'], text=True).splitlines()):
        output = project.parent / OUTPUT.parent
        if str(project) in run or not output.is_dir():
            continue
        # A project may take its assembly name from an import, so the name comes from what the compiler wrote.
        own = [output / path.relative_to(project.parent / 'obj/Release') for path in project.parent.glob('obj/Release/*/*.dll')]
        if not own or not all(path.is_file() for path in own):
            raise ValueError(f'No compiled Release output of {project}')
        assemblies += map(str, own)
    return sorted(assemblies)


def output_folders(projects):
    folders = {project: Path(project).parent / OUTPUT for project in projects}
    if missing := [project for project, folder in folders.items() if not (folder / f'{Path(project).stem}.dll').is_file()]:
        raise ValueError(f'No compiled Release output of {", ".join(missing)}')
    return [str(folder) for folder in folders.values()]


def pipe(source, sink):
    with subprocess.Popen(source, stdout=subprocess.PIPE) as producer:
        consumer = subprocess.run(sink, stdin=producer.stdout)
        producer.stdout.close()
    if producer.returncode or consumer.returncode:
        raise ValueError(f'{source[0]} exited with {producer.returncode} and {sink[0]} with {consumer.returncode}')


def pack(selection, folder):
    folder.mkdir(parents=True)
    archives = [(manifest, output_folders(manifest['projects'])) for manifest in planned_archives(selection).values()]
    assemblies = package_assemblies(selection)
    archives.append(({**this_run(selection), 'archive': PACKAGES, 'assemblies': assemblies}, assemblies))
    for manifest, paths in archives:
        name = manifest['archive']
        archive = folder / f'{name}.tar.zst'
        pipe(['tar', '-cf', '-', *paths], ['zstd', '-q', '-T0', '--long=27', '-o', archive])
        (folder / f'{name}.json').write_text(json.dumps(manifest, indent=2) + '\n')
        print(f'{name}: {len(paths)} paths, {archive.stat().st_size} bytes')


def take(selection, folder):
    roots = selection['output_roots']
    needed = {name: manifest for name, manifest in planned_archives(selection).items() if set(roots).intersection(manifest['projects'])}
    needed[PACKAGES] = {**this_run(selection), 'archive': PACKAGES}
    assemblies = []
    for name, expected in needed.items():
        packed = json.loads((folder / f'{name}.json').read_text())
        if name == PACKAGES:
            assemblies = packed.pop('assemblies')
        if packed != expected:
            wrong = sorted(key for key in packed.keys() | expected.keys() if packed.get(key) != expected.get(key))
            raise ValueError(f'The archive {name} is not the one this job planned. It differs in {", ".join(wrong)}')
    for name in needed:
        pipe(['zstd', '-q', '--long=27', '-dc', folder / f'{name}.tar.zst'], ['tar', '-xf', '-'])
        print(f'Unpacked {name}')
    output_folders(roots)
    if missing := [path for path in assemblies if not Path(path).is_file()]:
        raise ValueError(f'The archive {PACKAGES} does not hold {", ".join(missing)}')


def windows_output(selection, folder, *, unpack):
    roots = selection['windows_test_roots']
    parts = selection['windows_test_part_roots']
    selection = {'test_part_roots': parts, 'output_roots': roots}
    folder.mkdir(parents=True, exist_ok=unpack)
    for name, manifest in planned_archives(selection).items():
        projects = manifest['projects']
        if not set(roots).intersection(projects):
            continue
        metadata = folder / f'{name}.json'
        archive = folder / f'{name}.zip'
        if unpack:
            if json.loads(metadata.read_text()) != manifest:
                raise ValueError(f'The Windows archive {name} is not the output of this run, checkout and part')
            directories = tuple((Path(project).parent / OUTPUT).as_posix() + '/' for project in projects)
            with ZipFile(archive) as source:
                for path in source.namelist():
                    if not path.startswith(directories) or '..' in Path(path).parts or '\\' in path:
                        raise ValueError(f'Unexpected path in Windows archive {name}: {path}')
                    source.extract(path)
            output_folders(projects)
        else:
            with ZipFile(archive, 'w', ZIP_DEFLATED, compresslevel=1) as packed:
                for path in map(Path, output_folders(projects)):
                    for entry in sorted(path.rglob('*')):
                        if entry.is_file():
                            packed.write(entry, entry.as_posix())
            metadata.write_text(json.dumps(manifest, indent=2) + '\n')
            print(f'{name}: {len(projects)} projects, {archive.stat().st_size} bytes')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=('pack', 'take'))
    parser.add_argument('selection', type=Path, help='The plan that scripts/ci-product-build.py wrote for this job')
    parser.add_argument('folder', type=Path, help='Where the archives are')
    parser.add_argument('--windows', action='store_true', help='Use Windows test partitions and ZIP archives')
    args = parser.parse_args()
    try:
        selection = json.loads(args.selection.read_text())
        if args.windows:
            windows_output(selection, args.folder, unpack=args.command == 'take')
        else:
            {'pack': pack, 'take': take}[args.command](selection, args.folder)
    except (KeyError, OSError, subprocess.CalledProcessError, ValueError) as error:
        parser.exit(1, f'{error}\n')


if __name__ == '__main__':
    main()
