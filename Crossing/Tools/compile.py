"""Compile the actual .NET projects and preflight Unity sources without opening the Editor.

Preflight is not a player build. Use the matching imported package assemblies.
"""
import argparse
import fcntl
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

import managed as dotnet
import multiplayer
import projections
import toolchain

PROJECT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(PROJECT.parent / ".agents/skills/crossing-release/scripts"), str(PROJECT.parent / "benchmark")]
import isolation
import release
import submissions
MANAGED = {'checks':'Tests/Checks.csproj', 'diagnostics':'Diagnostics/Diagnostics.csproj',
           'server':'Server/CrossingServer.csproj'}
UNITY = ('client', 'diagnostic-client', 'editor')
PLANTS = Path('Valley/PlantCommands/Crossing.PlantCommands.asmdef')
BASE = ('UNITY_STANDALONE', 'UNITY_STANDALONE_OSX', 'UNITY_6000_0_OR_NEWER')
DEFINES = {'client': ('ENABLE_IL2CPP',), 'diagnostic-client': ('ENABLE_IL2CPP', 'CROSSING_DIAGNOSTICS'),
           'editor': ('UNITY_EDITOR',)}


def write_json(path, record):
    with tempfile.NamedTemporaryFile(mode='w', dir=path.parent, delete=False) as f:
        temp = Path(f.name)
        json.dump(record, f, sort_keys=True, indent=1)
    try:
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def run(command, cwd, log, env):
    started = time.monotonic()
    with log.open('w') as stream:
        result = isolation.command(command, cwd=cwd, env=env, stdout=stream,
                                   stderr=subprocess.STDOUT, timeout=240)
    if result.returncode:
        rows = log.read_text(errors='replace').splitlines()
        error = next((line for line in rows if re.search(r'\berror\b|validation failed',line,re.I)),
                     next((s for s in rows if s), str(result.returncode)))
        raise ValueError(f'{error}\nLog: {log}')
    return round(time.monotonic() - started, 3)


def fingerprints(paths):
    return {str(p): projections.digest(p) for p in paths}


def differences(previous, current):
    return [k for k in sorted(previous.keys()|current.keys()) if current.get(k) != previous.get(k)]


def check_variants(sources):
    # Unity's UAC0009 analyzer only runs in the Editor. Reject obsolete
    # conditionals before they can hide an ordinary-player code path.
    for path in sources:
        data = path.read_bytes()
        if b'DEVELOPMENT_BUILD' not in data:
            continue
        for line, raw in enumerate(data.decode('utf-8-sig').splitlines(), 1):
            code = raw.partition('//')[0]
            if re.match(r'^\s*#\s*(if|elif)\b', code) and re.search(r'\bDEVELOPMENT_BUILD\b', code):
                raise ValueError(f'{path}:{line} UAC0009: obsolete DEVELOPMENT_BUILD condition')


def check_player_calls(paths, checker, players, env, target):
    # Run on cache hits too. The checker reads metadata without loading the player.
    runtime = paths['csc'].with_suffix('.runtimeconfig.json')
    reserved = [*release.PRIVATE, *release.GPU_PROBES] if target == 'client' else []
    run([paths['dotnet'], 'exec', '--runtimeconfig', runtime, checker, *reserved, '--', *players],
        checker.parent, checker.with_suffix('.log'), env)


def include_watch(project, product):
    # Watch adds partial classes to two assemblies in a disposable project.
    # Catch stale private members in the ordinary diagnostic preflight, before
    # waiting for Unity import. A staged copy already supplies its own sources.
    from Atlas.inspection.stage import WATCH_SOURCES
    # The effects probe also calls the live wake, hull and settings APIs.
    # Compile the partial class here, independently of the archived driver.
    sources = [(relative, 'inspection') for relative in WATCH_SOURCES]
    sources.append(('Client/AtlasEffects.cs', 'effects'))
    for relative, folder in sources:
        assembly, name = relative.split('/')
        # Another partial or a --source in a different directory can have
        # the same filename. Only this project's staged path replaces the template.
        source = project/'Tools/Atlas'/folder/name
        staged = project/'Assets'/relative
        if staged in product[assembly]:
            if source in product[assembly]:
                raise ValueError(f'Duplicate Watch source {relative}')
            continue
        if source.is_symlink() or not source.is_file():
            raise ValueError(f'Missing or linked Watch source {source}')
        if source not in product[assembly]:
            product[assembly].append(source)


def simulation_assemblies(assets):
    # Preflight supplies only framework references to Core, then adds Core
    # to Link. Unity must enforce that same boundary, including on cache hits.
    core = assets/'Core/Crossing.Core.asmdef'
    link = assets/'Link/Crossing.Link.asmdef'
    for path, dependencies in ((core, []), (link, [core.stem])):
        definition = toolchain.read(path)
        if (not isinstance(definition, dict) or definition.get('name') != path.stem or
                definition.get('noEngineReferences') is not True or
                definition.get('references', []) != dependencies or
                definition.get('allowUnsafeCode', False) is not False or
                definition.get('autoReferenced', True) is not True or
                any(definition.get(key, []) != [] for key in ('precompiledReferences', 'optionalUnityReferences',
                    'includePlatforms', 'excludePlatforms', 'defineConstraints', 'versionDefines'))):
            raise ValueError(f'Simulation assembly disagrees with preflight: {path}')
    # A nested definition or another folder redirected into Core would make
    # the source partitions used by the compiler below incomplete.
    for path in assets.rglob('*.asm*'):
        if path.suffix in ('.asmdef', '.asmref') and path not in (core, link, assets/PLANTS):
            raise ValueError(f'Unmodelled Unity assembly boundary: {path}')
    return core, link


def plant_commands(assets):
    # Only the callback copying native BRG results can use unsafe code.
    path = assets/PLANTS
    definition = toolchain.read(path)
    if (definition.get('name') != path.stem or definition.get('allowUnsafeCode') is not True or
            definition.get('autoReferenced') is not True or definition.get('references') != ['Unity.Collections']):
        raise ValueError(f'Incorrect BRG output assembly: {path}')
    return path


def editor_test_reference(project, tools):
    # toolchain.resolve has checked the imported package graph and installed
    # built-ins against this lock. Use the selected Editor's own NUnit.
    package = 'com.unity.ext.nunit'
    pin = toolchain.read(project/'Packages/packages-lock.json')['dependencies'].get(package, {})
    root = Path(tools['paths']['scripting']).parent/'PackageManager/BuiltInPackages'/package
    metadata = toolchain.read(root/'package.json')
    if (pin.get('source') != 'builtin' or metadata.get('name') != package
            or metadata.get('version') != pin.get('version')):
        raise ValueError('Use the matching built-in NUnit package for Editor tests')
    return toolchain.file(root/'net472/unity-custom/nunit.framework.dll', 'Restore the selected Editor’s NUnit package.')


def unity(project, target, output, extra, references, defines, env, profile):
    tools = toolchain.resolve('preflight', project, assemblies=references)
    paths = {k:Path(v) for k,v in tools['paths'].items()}
    if references is not None:
        # Library/ScriptAssemblies must come from an import on the same pins.
        sibling = paths['assemblies'].parent.parent
        if paths['assemblies'].parent.name != 'Library' or paths['assemblies'].name != 'ScriptAssemblies':
            raise ValueError('Use the imported project Library/ScriptAssemblies directory')
        for relative in ('ProjectSettings/ProjectVersion.txt', 'Packages/manifest.json', 'Packages/packages-lock.json'):
            if projections.digest(sibling/relative) != projections.digest(project/relative):
                raise ValueError(f'Incompatible package references: {relative}')
    root, packages = paths['scripting'], paths['assemblies']
    if target == 'editor':
        nunit = editor_test_reference(project, tools)
    required = DEFINES[target]
    if defines and set(defines) != set(BASE + required):
        raise ValueError(f"Wrong defines for {target}. Expected {','.join(BASE + required)}")
    # Never mix a .dll from the editor with a production player assembly.
    platform = root/'Managed/UnityEngine'
    core_refs = [paths['netstandard'], *sorted((root/'NetStandard/compat/2.1.0/shims').glob('*/*.dll'))]
    player_refs = sorted(platform.glob('UnityEngine*.dll'))
    player_refs.extend(p for p in sorted(packages.glob('Unity*.dll')) if 'Editor' not in p.name)
    if target == 'editor':
        player_refs.extend(sorted(platform.glob('UnityEditor*.dll')))
        player_refs.extend(p for p in sorted(packages.glob('Unity*.dll')) if 'Editor' in p.name)
    assets = project/'Assets'
    core_definition, link_definition = simulation_assemblies(assets)
    plants = plant_commands(assets)
    product = {'Core':[], 'Link':[], 'Editor':[], 'Client':[], 'PlantCommands':[]}
    for source in sorted(assets.rglob('*.cs')):
        parts = source.relative_to(assets).parts[:-1]
        name = 'Editor' if 'Editor' in parts else parts[0] if parts and parts[0] in ('Core','Link') else 'Client'
        if source.is_relative_to(plants.parent):
            name = 'PlantCommands'
        product[name].append(source)
    for assembly, path in extra:
        if assembly == 'Editor' and target != 'editor':
            raise ValueError('Editor sources require the editor target')
        if path in product[assembly]:
            raise ValueError(f'Duplicate source {path}')
        product[assembly].append(path)
    if target == 'diagnostic-client':
        include_watch(project, product)
    shared = [Path(__file__).resolve(), Path(toolchain.__file__).resolve(), paths['csc'], paths['dotnet'],
              core_definition, link_definition,
              project/'ProjectSettings/ProjectVersion.txt']
    package_inputs = [project/'Packages/packages-lock.json', project/'Packages/manifest.json']
    # Seal exactly the inputs to each compiler invocation. An unchanged client
    # label need not recompile Core. Input order and symbols are also significant.
    info = {}
    def build(name, assembly, dependencies, engine=False):
        tests = name == 'EditorTests'
        flags = BASE + required + (('UNITY_INCLUDE_TESTS',) if tests else ())
        refs = [*core_refs, *dependencies, *(player_refs if engine else [])]
        sources = product['Editor' if tests else name]
        if not sources:
            raise ValueError(f'No {name} sources')
        inputs = shared + (package_inputs if engine else []) + sources + refs
        if name == 'PlantCommands':
            inputs.append(plants)
        if name == 'PlayerCalls' and target == 'client':
            inputs.append(Path(release.__file__).resolve())
        def state():
            return {**fingerprints(inputs), 'defines':list(flags), 'profile':profile,
                    'versions':tools['versions'], 'sourceOrder':[str(p) for p in sources]}
        before = state()
        checker = name == 'PlayerCalls'
        # InternalsVisibleTo requires the same Editor assembly identity.
        # Separate the outputs, diagnostics and cache receipts by directory.
        folder = output/'tests' if tests else output
        if tests:
            if folder.resolve() != folder:
                raise ValueError('Editor test compilation requires a separate local output folder')
            folder.mkdir(exist_ok=True)
        out = folder/(assembly + ('.exe' if checker else '.dll'))
        receipt = folder/(assembly+'.json')
        previous = {}
        try:
            previous = toolchain.read(receipt)
        except (FileNotFoundError, ValueError):
            pass
        reasons = differences(previous.get('inputs', {}), before) if previous else ['cold']
        if not reasons and (not out.is_file() or projections.digest(out) != previous.get('digest')):
            reasons = ['missing or changed assembly']
        if reasons:
            receipt.unlink(missing_ok=True)
            check_variants(sources)
            args = [paths['dotnet'], paths['csc'], '-nologo', '-noconfig', '-nostdlib+', '-deterministic+',
                    '-target:exe' if checker else '-target:library', '-langversion:9.0', '-optimize'+('+' if profile=='Release' else '-'),
                    '-define:'+','.join(flags), '-out:'+str(out)]
            if name == 'PlantCommands':
                args.append('-unsafe+')
            args += ['-r:'+str(p) for p in refs] + sources
            log = folder/(assembly+'.log')
            duration = run(args, folder, log, env)
            if state() != before:
                raise ValueError(f'{assembly} changed during compilation. Retry on a sealed source.')
            write_json(receipt, dict(inputs=before, digest=projections.digest(out)))
        else:
            duration=0
        if checker:
            return out
        info[name] = dict(sources=len(sources), compiled=bool(reasons), seconds=duration, invalidated=reasons)
        print(f"{target} {out.relative_to(output).with_suffix('')} {len(sources)} files · {reasons[0] if reasons else 'unchanged'}")
        return out
    core = build('Core',core_definition.stem,[])
    link = build('Link',link_definition.stem,[core])
    commands = build('PlantCommands',plants.stem,[],True)
    app = build('Client','Assembly-CSharp',[core,link,commands],True)
    if target == 'editor':
        dependencies = [core,link,commands,app]
        build('Editor','Assembly-CSharp-Editor',dependencies,True)
        build('EditorTests','Assembly-CSharp-Editor',[*dependencies,nunit],True)
    else:
        extensions = root/'BCLExtensions/TargetingPacks/netstandard2.1/ref'
        product['PlayerCalls'] = [Path(__file__).with_name('PlayerCalls.cs')]
        checker = build('PlayerCalls', 'PlayerCalls', [extensions/'System.Reflection.Metadata.dll',
                                                        extensions/'System.Collections.Immutable.dll'])
        check_player_calls(paths, checker, [core,link,commands,app], env, target)
    return dict(versions=tools['versions'], assemblies=info)


def managed(project, target, output, env, profile):
    tools = toolchain.resolve('scenario', project)
    log = output/'build.log'
    stamp = output/'managed.json'
    spec = project/MANAGED[target]
    artifacts = output/'artifacts'
    env = dict(env, DOTNET_ROOT=tools['paths']['dotnet_root'])
    def state(*, restore=False):
        return dotnet.inputs(project, spec, profile, tools, env, artifacts, restore=restore)
    def binaries():
        return fingerprints(sorted(p for p in (artifacts/'bin').rglob('*') if p.is_file()))
    # Check configuration and references before allowing restore. Its SDK
    # imports supply effective settings that must match after compilation.
    state()
    before = state(restore=True)
    previous = {}
    try:
        record = toolchain.read(stamp)
        if isinstance(record, dict) and isinstance(record.get('source'), dict):
            previous = record
    except (FileNotFoundError, ValueError):
        pass
    reasons = ['cold']
    if previous:
        prior = previous['source']
        reasons = differences(prior.get('files', {}), before['files'])
        reasons.extend(differences(prior.get('profile', {}), before['profile']))
        if not reasons and (not previous.get('outputs') or previous['outputs'] != binaries()):
            reasons.append('missing or changed assembly')
    # MSBuild uses timestamps. A restored input with different contents and
    # an older timestamp must still cause a real compiler invocation.
    stamp.unlink(missing_ok=True)
    command = [tools['paths']['dotnet'], 'build', spec, '-c', profile,
               '--artifacts-path', artifacts, '--no-restore', '--disable-build-servers', '-p:NuGetAudit=false',
               '-p:UseSharedCompilation=false', '-v:n']
    if reasons:
        command.append('-t:Rebuild')
    duration = run(command, project, log, env)
    lines = log.read_text(errors='replace')
    if 'Build succeeded.' not in lines:
        raise ValueError(f'Unconfirmed MSBuild result in {log}')
    compiled = 'Compilation request ' in lines or 'CompilerServer: tool' in lines
    if not compiled and (reasons or 'Skipping target "CoreCompile"' not in lines):
        raise ValueError(f'No compiler invocation or incremental verdict in {log}')
    dll = Path(before['profile']['TargetPath'])
    if (not dll.is_relative_to(artifacts/'bin') or not dll.is_file() or
            before != state()):
        raise ValueError(f'Build output missing or {target} inputs changed. See {log}')
    write_json(stamp, dict(source=before, outputs=binaries()))
    if compiled and not reasons:
        reasons.append('MSBuild incremental decision')
    print(f"{target} {profile} · {reasons[0] if reasons else 'unchanged'} · {log}")
    return dict(versions=tools['versions'], seconds=duration, log=str(log), compiled=compiled,
                invalidated=reasons, evidence=projections.digest(stamp))


def source(value):
    group, sep, file = value.partition('=')
    if not sep or group not in ('Core','Link','Client','Editor') or not file.endswith('.cs'):
        raise argparse.ArgumentTypeError('Expected Core|Link|Client|Editor=FILE.cs')
    return group, Path(file).resolve(strict=True)


def compile_target(item):
    project, target, output, args, proof = item
    output.mkdir(exist_ok=True, parents=True)
    # Sibling targets have independent intermediates. Keep each reservation
    # below the source project even for an external --output, so an import
    # or other writer of the whole project still excludes these readers.
    with tempfile.TemporaryDirectory(dir=project/'Builds', prefix='.preflight-') as reservation, \
            isolation.slot('managed', args.wait, project=reservation), \
            tempfile.TemporaryDirectory(prefix='compiler-') as tmp:
        # Roslyn otherwise sizes each compilation for every core on the host.
        env = dict(os.environ, DOTNET_PROCESSOR_COUNT=str(math.ceil(isolation.COST['managed'][0])),
                   DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_TELEMETRY_OPTOUT='1',
                   DOTNET_CLI_HOME=str(output/'sdk'), DOTNET_CLI_USE_MSBUILD_SERVER='0', DOTNET_NOLOGO='1',
                   DOTNET_CLI_UI_LANGUAGE='en-US', TMPDIR=tmp, TMP=tmp, TEMP=tmp)
        toolchain.scratch(output)
        if projections.check(project, cache=False)[0] != proof:
            raise ValueError('Scale inputs changed while waiting for compilation')
        if target in MANAGED:
            result = managed(project, target, output, env, args.profile)
        else:
            result = unity(project, target, output, args.source, args.assemblies, args.define, env, args.profile)
        return dict(target=target, profile=args.profile, **result)


def checked_results(items, rows):
    """Validate the entire cohort before publishing any success receipts."""
    results = {}
    for index, result in rows:
        if type(index) is not int or index not in range(len(items)) or index in results:
            raise ValueError('Unexpected or duplicate compilation index')
        _, target, output, args, _ = items[index]
        if (not isinstance(result, dict) or result.get('target') != target or
                result.get('profile') != args.profile or not result.get('versions')):
            raise ValueError(f'Wrong compilation result for {target} {args.profile}')
        if target in MANAGED:
            if (result.get('log') != str(output/'build.log') or
                    result.get('evidence') != projections.digest(output/'managed.json')):
                raise ValueError(f'Missing or changed {target} build evidence')
        else:
            layers = {'Core', 'Link', 'Client', 'PlantCommands'}
            if target == 'editor':
                layers.update(('Editor', 'EditorTests'))
            if set(result.get('assemblies', {})) != layers:
                raise ValueError(f'Incomplete {target} assembly list')
        results[index] = result
    if len(results) != len(items):
        raise ValueError('Missing compilation targets')
    return results


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('--project', default=PROJECT, type=Path, help='path to Crossing')
    cli.add_argument('--assemblies', type=Path, help='package ScriptAssemblies from a matching import')
    cli.add_argument('--target', action='append', choices=(*MANAGED,*UNITY,'all'))
    cli.add_argument('--profile', default='Release', choices=('Release','Debug'))
    cli.add_argument('--output', type=Path, help='disposable output root')
    cli.add_argument('--jobs', type=submissions.jobs, help='maximum simultaneous targets, 1 for serial')
    submissions.add_wait(cli)
    cli.add_argument('--define', action='append', help='require this explicit set of symbols (repeat per symbol)')
    cli.add_argument('--source', type=source, action='append', default=[], help='extra Unity source, e.g. Client=fixture.cs')
    args = cli.parse_args(argv)
    project = args.project.resolve(strict=True)
    with isolation.producer('preflight', project):
        return _compile(args, cli, project)


def _compile(args, cli, project):
    targets = args.target or ['all']
    if len(set(targets)) != len(targets) or ('all' in targets and len(targets) != 1):
        cli.error('Duplicate compilation target')
    if targets == ['all']:
        targets = [*MANAGED, *UNITY]
    if (args.source or args.define) and any(t in MANAGED for t in targets):
        cli.error('Specify a Unity target for additional sources or defines')
    base = (args.output or project/'Builds/Preflight').resolve()
    if base == project or base in project.parents or (project in base.parents and project/'Builds' not in base.parents):
        cli.error('Choose a disposable directory outside source inputs')
    base.mkdir(exist_ok=True, parents=True)
    def prerequisites():
        toolchain.scratch(base)
        for operation in dict.fromkeys('scenario' if t in MANAGED else 'preflight' for t in targets):
            tools = toolchain.resolve(operation, project, assemblies=args.assemblies)
            if operation == 'preflight' and 'editor' in targets:
                editor_test_reference(project, tools)
        for target in targets:
            if target in MANAGED and not (project/MANAGED[target]).is_file():
                raise ValueError(f'Missing {project/MANAGED[target]}')
        proof = projections.check(project, cache=False)[0]
        multiplayer.check(project, args.source)
        return proof

    for target in targets:
        folder = base/args.profile/target
        if folder.resolve() != folder:
            cli.error('Compilation targets require separate local output folders')
    with (base/'.compile.lock').open('a') as guard:
        fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        for target in targets:
            (base/args.profile/target/'result.json').unlink(missing_ok=True)
        proof = prerequisites()
        builds = project/'Builds'
        if builds.is_symlink():
            raise ValueError('Expected a local project build directory')
        builds.mkdir(exist_ok=True)
        items = [(project, target, base/args.profile/target, args, proof) for target in targets]
        width = min(len(items), submissions.width(args.jobs, 'managed'))
        completed = checked_results(items, submissions.completed(compile_target, items, width))
        final, status = projections.check(project, cache=base)
        if final != proof:
            raise ValueError('Scale inputs changed during preflight')
        for index, (_, target, output, _, _) in enumerate(items):
            write_json(output/'result.json', dict(result='pass', catalogue=proof, validation=status,
                                                   **completed[index]))


if __name__ == '__main__':
    os.umask(0o077)
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as exc:
        sys.exit(f'Preflight: {exc}')
