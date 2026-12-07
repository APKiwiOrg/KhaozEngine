#!/usr/bin/env python3
"""#1755. Exercise real MSBuild policy and both pack scripts in a bounded throwaway repository."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--artifact-proof', action='store_true', help='Also build the real physics project in both modes and inspect a private package.')
parser.add_argument('--prebuilt-normal-since', type=Path, metavar='BUILD_STAMP',
                    help='Use the normal Release DLL created after this build started.')
options = parser.parse_args()
if options.prebuilt_normal_since and not options.artifact_proof:
    parser.error('--prebuilt-normal-since requires --artifact-proof')


def run(root, *args, code=0, env=None, diagnostic=None):
    result = subprocess.run(args, cwd=root, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    assert result.returncode == code, (args, result.returncode, result.stdout)
    if diagnostic:
        assert f'error {diagnostic}:' in result.stdout, result.stdout
    return result.stdout


# The engine assemblies a build of KhaozEngine.TileWorld.Physics grants internals to. The research build adds only the
# benchmark harness, and the shipped package takes the normal build.
NORMAL_FRIENDS = {'KhaozEngine.Server.Tests', 'KhaozEngine.TileWorld.Physics.Tests',
                  'KhaozEngine.TileWorld.Physics.FloatingPoint.Tests'}
CENSUS_FRIENDS = NORMAL_FRIENDS | {'KhaozEngine.Benchmarks'}


def friends(data):
    """Engine names in the DLL's one-string attribute blobs, apart from its own name, which its title and product
    attributes carry. A blob is prolog 01 00, a one-byte length, the UTF-8 string and no named arguments. In this
    assembly the only such engine names are its InternalsVisibleTo friends."""
    names = set()
    for match in re.finditer(rb'\x01\x00([\x01-\x7f])(KhaozEngine\.[\x21-\x7e]+?)\x00\x00', data):
        if match.group(1)[0] == len(match.group(2)):
            names.add(match.group(2).decode())
    return names - {'KhaozEngine.TileWorld.Physics'}


with tempfile.TemporaryDirectory(prefix='khaozengine-census-build-') as temporary:
    scratch = Path(temporary).resolve()
    root = scratch / 'repo'
    (root / 'build').mkdir(parents=True)
    (root / 'scripts').mkdir()
    for name in ('WaterPrismCensus.props', 'WaterPrismCensus.targets'):
        shutil.copy2(ROOT / 'build' / name, root / 'build' / name)
    (root / 'Directory.Build.props').write_text('''<Project><PropertyGroup>
<TargetFramework>net10.0</TargetFramework><KhaozEngineVersion>0.0.0</KhaozEngineVersion>
<Version>$(KhaozEngineVersion)</Version><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
</PropertyGroup><Import Project="build/WaterPrismCensus.props" /></Project>''')
    (root / 'Directory.Build.targets').write_text('<Project><Import Project="build/WaterPrismCensus.targets" /></Project>')
    for name, packable in (('Library', 'true'), ('Tests', 'false')):
        (root / f'{name}.csproj').write_text(
            f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsPackable>{packable}</IsPackable></PropertyGroup></Project>')
    (root / 'KhaozEngine.slnx').write_text('<Solution><Project Path="Library.csproj" /><Project Path="Tests.csproj" /></Solution>')
    for name in ('pack-packages.sh', 'pack-local-feed.sh', 'pack-standard.sh', 'tag-standard.sh',
                 'check-shader-package-graph.py'):
        shutil.copy2(ROOT / 'scripts' / name, root / 'scripts' / name)
    (root / 'scripts/check-doc-versions.sh').touch()
    fixture = ROOT / 'scripts/tests/pack-stage-fixture.py'
    run(root, sys.executable, '-B', str(fixture), 'copy', str(root))
    tool = root / 'tools/Coverage.Verify'
    tool.mkdir(parents=True)
    (tool / 'Coverage.Verify.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk" />')
    for name in ('KhaozEngine.Native.csproj', 'README.md', 'buildTransitive/KhaozEngine.Native.targets'):
        (root / 'native' / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / 'native' / name, root / 'native' / name)
    run(root, 'git', 'init', '-q', '--initial-branch=main')
    run(root, 'git', 'add', '.')
    run(root, 'git', '-c', 'user.name=Build fixture', '-c', 'user.email=build@example.invalid',
        '-c', 'commit.gpgsign=false', 'commit', '-qm', 'test(build): fixture')
    properties = ('IsPackable,OutputPath,OutDir,TargetDir,TargetPath,IntermediateOutputPath,MSBuildProjectExtensionsPath,ProjectAssetsFile')
    # Query the real engine root too, so dropping a root import cannot leave the fixture passing.
    engine_project = ROOT / 'KhaozEngine.TileWorld.Physics/KhaozEngine.TileWorld.Physics.csproj'
    normal = json.loads(run(ROOT, 'dotnet', 'msbuild', str(engine_project), '-p:Configuration=Release',
                            '-getProperty:' + properties))['Properties']
    census = json.loads(run(ROOT, 'dotnet', 'msbuild', str(engine_project), '-p:Configuration=Release',
                            '-p:WaterPrismCensus=true', '-getProperty:' + properties))['Properties']
    assert normal['IsPackable'] == 'true' and census['IsPackable'] == 'false'
    for key, base in (('OutDir', 'bin'), ('TargetDir', 'bin'), ('TargetPath', 'bin'), ('IntermediateOutputPath', 'obj'),
                      ('MSBuildProjectExtensionsPath', 'obj'), ('ProjectAssetsFile', 'obj')):
        actual = (engine_project.parent / census[key]).resolve()
        assert actual.is_relative_to(engine_project.parent / base / 'water-prism-census'), (key, actual)
        assert actual != (engine_project.parent / normal[key]).resolve(), key
    run(root, 'dotnet', 'msbuild', 'Library.csproj', '-target:ValidateWaterPrismCensusOutputPaths')
    for override in ('OutDir=bin/Release/net10.0/', 'OutputPath=bin/Release/', 'BaseOutputPath=bin/',
                     'BaseIntermediateOutputPath=obj/', 'IntermediateOutputPath=obj/Release/',
                     'MSBuildProjectExtensionsPath=obj/', 'TargetDir=bin/Release/net10.0/',
                     'TargetPath=bin/Release/net10.0/Library.dll', 'TargetRefPath=bin/Release/ref/Library.dll',
                     'RestoreOutputPath=obj/', 'RestoreOutputAbsolutePath=obj/', 'ProjectAssetsFile=obj/project.assets.json'):
        run(root, 'dotnet', 'msbuild', 'Library.csproj', '-target:ValidateWaterPrismCensusOutputPaths',
            '-p:WaterPrismCensus=true', '-p:' + override, code=1, diagnostic='KECENSUS002')
    run(root, 'dotnet', 'msbuild', 'Library.csproj', '-target:ValidateWaterPrismCensusOutputPaths',
        '-p:WaterPrismCensus=true', env=dict(os.environ, OutDir='bin/Release/net10.0/'), code=1, diagnostic='KECENSUS002')
    response = root / 'unsafe.rsp'
    response.write_text('-p:OutDir=bin/Release/net10.0/\n')
    run(root, 'dotnet', 'msbuild', 'Library.csproj', '@' + str(response), '-target:ValidateWaterPrismCensusOutputPaths',
        '-p:WaterPrismCensus=true', code=1, diagnostic='KECENSUS002')
    # Layout inputs are allowed when their effective destinations remain isolated.
    for flags in (['-p:AppendTargetFrameworkToOutputPath=false'],
                  ['-p:ArtifactsPath=ordinary-artifacts', '-p:UseArtifactsOutput=true'],
                  ['-p:ArtifactsPath=ordinary-artifacts', '-p:UseArtifactsOutput=true', '-p:UseArtifactsIntermediateOutput=false']):
        run(root, 'dotnet', 'msbuild', 'Library.csproj', '-target:ValidateWaterPrismCensusOutputPaths',
            '-p:WaterPrismCensus=true', *flags)
        run(root, 'dotnet', 'msbuild', 'Library.csproj', '-target:ValidateWaterPrismCensusOutputPaths',
            '-p:WaterPrismCensus=true', *flags, '-p:OutDir=bin/Release/net10.0/', code=1, diagnostic='KECENSUS002')
    # A bad referenced project must fail even when its parent has safe destinations.
    child = root / 'Child'
    child.mkdir()
    (child / 'Child.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutDir Condition="'$(WaterPrismCensus)' == 'true'">bin/Release/net10.0/</OutDir>
</PropertyGroup></Project>''')
    (root / 'Parent.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
<ProjectReference Include="Child/Child.csproj" /></ItemGroup></Project>''')
    run(root, 'dotnet', 'restore', 'Parent.csproj', '-p:WaterPrismCensus=true', code=1, diagnostic='KECENSUS002')
    (root / 'BadIntermediate.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
<IntermediateAssembly Include="obj/Release/normal.dll" /></ItemGroup></Project>''')
    run(root, 'dotnet', 'msbuild', 'BadIntermediate.csproj', '-target:ValidateWaterPrismCensusOutputPaths',
        '-p:WaterPrismCensus=true', code=1, diagnostic='KECENSUS002')
    for project in ('Library.csproj', 'Tests.csproj', 'KhaozEngine.slnx'):
        run(root, 'dotnet', 'pack', project, '--no-build', '--no-restore', '-p:WaterPrismCensus=true',
            code=1, diagnostic='KECENSUS001')
    run(root, 'dotnet', 'publish', 'Library.csproj', '--no-build', '--no-restore', '-p:WaterPrismCensus=true',
        code=1, diagnostic='KECENSUS001')
    stage = scratch / 'native-stage'
    run(root, sys.executable, '-B', str(fixture), 'stage', str(root), str(stage))
    direct_feed = scratch / 'distribution-feed'
    private_feed = scratch / 'private-feed'
    environment = dict(os.environ, KHAOZENGINE_FEED=str(private_feed), KHAOZ_NATIVE_STAGE=str(stage))
    pack_commands = (
        (('sh', 'scripts/pack-packages.sh', '-c', 'Release', '-o', str(direct_feed)), direct_feed),
        (('sh', 'scripts/pack-local-feed.sh'), private_feed),
    )
    expected_packages = {'Library.0.0.0.nupkg', 'Coverage.Verify.0.0.0.nupkg', 'KhaozEngine.Native.0.0.0.nupkg'}
    for census_enabled in (True, False):
        for command, feed in pack_commands:
            run(root, *command, f'-p:WaterPrismCensus={str(census_enabled).lower()}',
                env=environment, code=1 if census_enabled else 0, diagnostic='KECENSUS001' if census_enabled else None)
            if census_enabled:
                assert not list(scratch.rglob('*.nupkg'))
                assert set(scratch.rglob('*.dll')) == {stage / 'lib/win-x64/khaoz_native.dll'}
            else:
                packages = {package.name for package in feed.glob('*.nupkg')}
                assert packages == expected_packages, (command, packages)
                with zipfile.ZipFile(feed / 'KhaozEngine.Native.0.0.0.nupkg') as package:
                    notices = package.read('THIRD-PARTY-NOTICES.txt')
                    assert b'notices/physics-jolt.txt' in notices
                    assert notices == (stage / 'THIRD-PARTY-NOTICES.txt').read_bytes()
print('census build policy passed with paired controls and refusals for both pack scripts')

if options.artifact_proof:
    start = time.monotonic()
    project = ROOT / 'KhaozEngine.TileWorld.Physics/KhaozEngine.TileWorld.Physics.csproj'
    normal_dll = project.parent / 'bin/Release/net10.0/KhaozEngine.TileWorld.Physics.dll'
    census_dll = project.parent / 'bin/water-prism-census/Release/net10.0/KhaozEngine.TileWorld.Physics.dll'
    (ROOT / 'local-feed').mkdir(exist_ok=True)
    if options.prebuilt_normal_since:
        evaluated_dll = (project.parent / normal['TargetPath']).resolve()
        assert evaluated_dll == normal_dll.resolve() and not normal_dll.is_symlink(), evaluated_dll
        assert normal_dll.stat().st_mtime_ns >= options.prebuilt_normal_since.stat().st_mtime_ns, normal_dll
        print('Using the normal Release DLL from the product build')
    else:
        run(ROOT, 'dotnet', 'build', str(project), '-c', 'Release')
    normal_bytes = normal_dll.read_bytes()
    assert b'TileWaterCensus' not in normal_bytes and b'KhaozEngine.Benchmarks' not in normal_bytes
    assert friends(normal_bytes) == NORMAL_FRIENDS, friends(normal_bytes)
    normal_hash = hashlib.sha256(normal_bytes).hexdigest()
    normal_time = normal_dll.stat().st_mtime_ns
    run(ROOT, 'dotnet', 'build', str(project), '-c', 'Release', '-p:WaterPrismCensus=true')
    assert hashlib.sha256(normal_dll.read_bytes()).hexdigest() == normal_hash
    assert normal_dll.stat().st_mtime_ns == normal_time
    research = census_dll.read_bytes()
    assert b'TileWaterCensus' in research and b'KhaozEngine.Benchmarks' in research
    assert friends(research) == CENSUS_FRIENDS, friends(research)
    with tempfile.TemporaryDirectory(prefix='khaozengine-census-package-') as temporary:
        output = Path(temporary).resolve()
        run(ROOT, 'dotnet', 'pack', str(project), '-c', 'Release', '--no-build', '--no-restore', '-o', str(output),
            env=dict(os.environ, KHAOZENGINE_FEED=str(output)))
        packages = list(output.glob('KhaozEngine.TileWorld.Physics.*.nupkg'))
        assert len(packages) == 1
        with zipfile.ZipFile(packages[0]) as package:
            data = package.read('lib/net10.0/KhaozEngine.TileWorld.Physics.dll')
            assert data == normal_bytes
            assert b'TileWaterCensus' not in data and b'KhaozEngine.Benchmarks' not in data
            assert friends(data) == NORMAL_FRIENDS, friends(data)
    print(json.dumps({'artifactProofSeconds': round(time.monotonic() - start, 3),
                      'normalDllSha256': normal_hash, 'normalDllUnchanged': True, 'normalPackageClean': True}))
