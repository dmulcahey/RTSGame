"""Offline discovery for one Crossing operation. Never installs, launches a GUI or contacts a bridge."""
import argparse
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

PROJECT = Path(__file__).resolve().parents[1]
DEPENDENCIES = Path(__file__).resolve().parent / "dependencies"
OPERATIONS = ("scenario", "check", "host", "native", "editor", "pipeline", "preflight",
              "blender", "atlas", "browser", "profile", "media", "sign", "source", "uv")
CLI_ENV = dict(UNITY_NO_UPDATE_CHECK="1", UNITY_NO_CRASH_REPORT="1", DO_NOT_TRACK="1",
               UNITY_NO_CLI_INVOKED_TELEMETRY="1", UNITY_NON_INTERACTIVE="1", UNITY_NO_BANNER="1")
# GitHub CLI telemetry writes .local/state/gh/device-id even for --version.
# Without HOME that path is relative to the caller's working directory.
GH_ENV = dict(GH_NO_UPDATE_NOTIFIER="1", GH_TELEMETRY="disabled")

EDITOR_OFFLINE = '''(version 1)
(allow default)
(deny network-outbound (require-all (remote ip) (require-not (remote ip "localhost:*"))))
(deny network-inbound (require-all (remote ip) (require-not (remote ip "localhost:*"))))'''


def require(ok, remedy):
    if not ok:
        raise ValueError(remedy)


def read(path):
    # The Unity package resolver rejects duplicate keys. Python normally
    # keeps the last value, letting an unusable manifest pass preflight.
    def distinct(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, f"Duplicate JSON key {key!r} in {path}")
            result[key] = value
        return result
    return json.loads(path.read_bytes(), object_pairs_hook=distinct)


def run(*args, cwd=None, **env):
    child = subprocess.run(args, cwd=cwd, stdin=subprocess.DEVNULL, capture_output=True,
                           env=dict(os.environ, **env), text=True, timeout=15)
    require(child.returncode == 0, f"{args[0]} failed ({child.returncode}) {child.stderr[:240].strip()}")
    return child.stdout.strip()


def executable(name, override, *candidates):
    # An explicit bad override must not silently select a different installation.
    for candidate in ([os.environ[override]] if override in os.environ else (*candidates, name)):
        found = shutil.which(str(candidate))
        if found:
            # Keep virtual-environment links intact.
            return Path(found).absolute()
    raise ValueError(f"Missing {name}. Set {override} to its installed executable.")


def file(path, remedy):
    require(path.is_file() and path.stat().st_size, f"Missing {path}. {remedy}")
    return path


def arm64(binary):
    require("arm64" in run("/usr/bin/file", "-bL", str(binary)), f"Need an arm64 build of {binary}")


def dotnet(project, paths, versions, host):
    spec = "Server/CrossingServer.csproj" if host else "Tests/Checks.csproj"
    xml = ET.parse(project / spec)
    target = xml.findtext(".//TargetFramework")
    require(target and re.fullmatch(r"net\d+\.\d+", target), f"Check TargetFramework in {spec}")
    tf = target[3:]
    preferred = [Path(os.environ["DOTNET_ROOT"]) / "dotnet"] if os.getenv("DOTNET_ROOT") else []
    binary = executable("dotnet", "DOTNET_BIN", *preferred)
    env = dict(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    # The selected SDK can depend on global.json. Query in the actual project.
    version = run(binary, "--version", cwd=project, **env)
    require(re.fullmatch(re.escape(tf) + r"\.\d+", version), f"Need a stable {target} SDK for {spec}, got {version}. Check DOTNET_BIN and global.json.")
    roots = [Path(line.split("[", 1)[1][:-1]).parent for line in run(binary, "--list-sdks", cwd=project, **env).splitlines()
             if line.startswith(version + " [") and line.endswith("]")]
    require(len(roots) == 1, f"Expected one SDK root for {version}. Check DOTNET_ROOT.")
    root = roots[0].resolve()
    require(not preferred or preferred[0].parent.resolve() == root, f"DOTNET_ROOT does not match {root}")
    actual = file(root / "dotnet", "Repair the .NET SDK installation.")
    if sys.platform == "darwin" and platform.machine() == "arm64":
        arm64(actual)
    paths.update(dotnet=actual, dotnet_root=root, csc=file(root / "sdk" / version / "Roslyn/bincore/csc.dll", "Repair the selected SDK."))
    versions["dotnet"] = version
    runtimes = [p for p in (root / "shared/Microsoft.NETCore.App").glob(tf + ".*") if re.fullmatch(r"\d+\.\d+\.\d+", p.name)]
    require(runtimes, f"Install the {target} runtime in {root}.")
    runtime = max(runtimes, key=lambda p: tuple(map(int, p.name.split("."))))
    file(runtime / "libcoreclr.dylib" if sys.platform == "darwin" else runtime / "System.Private.CoreLib.dll", "Repair the selected runtime.")
    versions["runtime"] = runtime.name
    if host:
        require(xml.findtext(".//RuntimeIdentifier") == "osx-arm64" and xml.findtext(".//PublishAot") == "true",
                f"Restore osx-arm64 Native AOT in {spec}.")
        paths["ilc"] = file(root / "packs/runtime.osx-arm64.Microsoft.DotNet.ILCompiler" / runtime.name / "tools/ilc",
                            "Restore the matching Native AOT compiler before offline host builds.")
        prefix = Path(os.getenv("HOMEBREW_PREFIX", "/opt/homebrew")) / "opt"
        for package, libraries in (("openssl@3", ("ssl", "crypto")), ("zstd", ("zstd",)),
                                   ("brotli", ("brotlidec", "brotlienc", "brotlicommon"))):
            for lib in libraries:
                paths[lib] = file(prefix / package / "lib" / f"lib{lib}.a", f"Restore {package} static libraries.")


def check_import(library, version, lock):
    # Changing the checkout's pins does not update its previously imported DLLs.
    # Consult the resolution Unity recorded for this Library during import.
    remedy = f"Reimport {library.parent} with Unity {version} and the current lock or pass --assemblies from that import."
    receipt = read(file(library / "PackageManager/projectResolution.json", remedy))
    require(receipt["context"]["unityVersion"] == version, f"Stale Editor import. {remedy}")
    resolved = receipt["outputs"]
    require(len(resolved) == len(lock), f"Stale package set. {remedy}")
    for name, package in lock.items():
        record = resolved.get(name + "@" + package["version"], {})
        require(record.get("name") == name and record.get("version") == package["version"]
                and record.get("source") == package["source"], f"Stale imported {name}. {remedy}")


def player_settings(project):
    # Match the serialized Unity 6000.7 Standalone enums and reject duplicate
    # selections before an Editor import or an expensive player build.
    folder = project / "ProjectSettings"
    require(not os.getenv("IL2CPP_ADDITIONAL_ARGS", "").strip(),
            "Unset IL2CPP_ADDITIONAL_ARGS. Configure player compiler flags in the project.")
    settings = (folder / "ProjectSettings.asset").read_text()
    for key, expected in (("scriptingBackend", "1"), ("platformArchitecture", "1"),
                          ("il2cppCompilerConfiguration", "1"), ("il2cppCodeGeneration", "0")):
        blocks = re.findall(rf"^  {key}:\n((?:    [^\n]*\n)+)", settings, re.M)
        require(len(blocks) == 1 and re.findall(r"^    Standalone: (.*)$", blocks[0], re.M) == [expected],
                f"Restore IL2CPP, Apple silicon, Release and OptimizeSpeed in ProjectSettings.asset ({key}).")
    require(re.findall(r"^  additionalIl2CppArgs: (.*)$", settings, re.M) == ["--compiler-flags=-ffp-contract=off"],
            "Restore the IL2CPP contraction setting in ProjectSettings.asset.")
    graphics = (folder / "GraphicsSettings.asset").read_text()
    require(re.findall(r"^  m_BrgStripping: (.*)$", graphics, re.M) == ["2"],
            "Keep all BatchRendererGroup shader variants in GraphicsSettings.asset.")


def mac_player_module(contents, version, paths):
    support = contents.parents[1] / "PlaybackEngines/MacStandaloneSupport"
    player = support / "Variations/macos_arm64_player_nondevelopment_il2cpp/UnityPlayer.app/Contents"
    remedy = f"Install Mac Build Support (IL2CPP) for the selected Unity {version} ARM64 Editor."
    for key, path in (("player", player / "MacOS/UnityPlayer"),
                      ("player_runtime", player / "Frameworks/UnityPlayer.dylib"),
                      ("il2cpp", contents / "Resources/Scripting/il2cpp/build/deploy/il2cpp")):
        paths[key] = file(path, remedy)
        arm64(path)
    require(os.access(paths["il2cpp"], os.X_OK), remedy)
    paths["il2cpp_core"] = file(support / "il2cpp/unityaot/arm64/lib/System.Private.CoreLib.dll", remedy)


def package_pins(project):
    """Validate the resolved graph without second-guessing Unity's version selection."""
    folder = project / "Packages"
    manifest = read(folder / "manifest.json")["dependencies"]
    lock = read(folder / "packages-lock.json")["dependencies"]
    require(isinstance(manifest, dict) and isinstance(lock, dict) and "com.unity.pipeline" in manifest,
            "Restore the Unity package dependencies, including com.unity.pipeline.")
    for package, pin in manifest.items():
        require(isinstance(pin, str) and pin and isinstance(lock.get(package), dict) and
                lock[package].get("version") == pin and lock[package].get("depth") == 0,
                f"Resolve {package} {pin} in an isolated import and restore its lock.")
    for package, entry in lock.items():
        require(isinstance(entry, dict) and isinstance(entry.get("dependencies"), dict)
                and entry.get("version") and entry.get("source"), f"Invalid lock entry for {package}")
        missing = entry["dependencies"].keys() - lock.keys()
        require(not missing, f"Missing locked dependencies for {package}: {sorted(missing)}")
    return manifest, lock


def editor(project, paths, versions, operation, assemblies):
    source = (project / "ProjectSettings/ProjectVersion.txt").read_text()
    match = re.fullmatch(r"m_EditorVersion: (\d+\.\d+\.\d+f\d+)\s+m_EditorVersionWithRevision: \1 \(([a-f0-9]{12})\)\s*", source)
    require(match, "Restore ProjectVersion.txt with the stable Editor and matching revision.")
    version, revision = match.groups()
    default = Path("/Applications/Unity/Hub/Editor") / version / "Unity.app/Contents/MacOS/Unity"
    local = tools_root() / "Unity" / version / "Unity.app/Contents/MacOS/Unity"
    engine = executable(default, "UNITY_EDITOR", local).resolve()
    contents = engine.parents[1]
    info = plistlib.loads((contents / "Info.plist").read_bytes())
    require(engine.name == "Unity" and info.get("CFBundleVersion") == version and info.get("UnityBuildNumber") == revision,
            f"Set UNITY_EDITOR to the Unity {version} ({revision}) executable.")
    arm64(engine)
    versions.update(editor=version, revision=revision)
    paths["editor"] = engine
    player_settings(project)
    manifest, lock = package_pins(project)
    resources = contents / "Resources"
    for package, details in lock.items():
        if details["source"] == "builtin":
            spec = resources / "PackageManager/BuiltInPackages" / package / "package.json"
            require(read(spec)["version"] == details["version"], f"{package} mismatches {version}. Restore matching built-in packages.")
    versions["pipeline"] = manifest["com.unity.pipeline"]
    scripting = resources / "Scripting"
    sdk = scripting / "DotNetSdk"
    compilers = list((sdk / "sdk").glob("*/Roslyn/bincore/csc.dll"))
    require(len(compilers) == 1, f"Expected one Unity Roslyn compiler under {sdk}. Repair the Editor installation.")
    paths.update(scripting=scripting, dotnet=file(sdk / "dotnet", "Restore the Unity SDK."), csc=compilers[0],
                 netstandard=file(scripting / "NetStandard/ref/2.1.0/netstandard.dll", "Restore the Unity reference assemblies."))
    versions["sdk"] = compilers[0].parents[2].name
    if operation == "preflight":
        directory = Path(assemblies or project / "Library/ScriptAssemblies").resolve()
        for assembly in ("Unity.RenderPipelines.Core.Runtime", "Unity.RenderPipelines.Universal.Runtime", "UnityEngine.UI"):
            binary = file(directory / (assembly + ".dll"), "Import an isolated copy with Tools/editor.sh import or pass --assemblies from that import.")
            with binary.open("rb") as stream:
                require(stream.read(2) == b"MZ", f"Invalid assembly {binary}. Reimport the selected revision.")
        require(directory.name == "ScriptAssemblies" and directory.parent.name == "Library",
                "Pass --assemblies from the matching import's Library/ScriptAssemblies.")
        donor = directory.parent.parent
        require((donor / "ProjectSettings/ProjectVersion.txt").read_text() == source and
                read(donor / "Packages/packages-lock.json")["dependencies"] == lock,
                f"Stale Unity assemblies at {directory}. Reimport with the same Editor and package lock.")
        check_import(directory.parent, version, lock)
        paths["assemblies"] = directory
    else:
        mac_player_module(contents, version, paths)


def native(paths, versions):
    xcode = Path(run("/usr/bin/xcode-select", "-p"))
    paths["clang"] = executable("clang", "CLANG", run("/usr/bin/xcrun", "--find", "clang"))
    paths["macos_sdk"] = Path(run("/usr/bin/xcrun", "--sdk", "macosx", "--show-sdk-path"))
    require(paths["macos_sdk"].is_dir() and paths["macos_sdk"].is_relative_to(xcode),
            "Set DEVELOPER_DIR to the installed Xcode Developer directory with the macOS SDK.")
    info = plistlib.loads((xcode.parent / "version.plist").read_bytes())
    versions["xcode"] = info["CFBundleShortVersionString"] + " " + info["ProductBuildVersion"]
    versions["clang"] = run(paths["clang"], "--version").splitlines()[0]
    require("Apple clang" in versions["clang"] and "arm64" in run(paths["clang"], "-dumpmachine"),
            "Select the Apple arm64 toolchain with DEVELOPER_DIR and CLANG.")


def browser(paths, versions, tools):
    paths["node"] = executable("node", "NODE_BIN")
    versions["node"] = run(paths["node"], "--version")
    require(re.fullmatch(r"v\d+\.\d+\.\d+", versions["node"]) and int(versions["node"][1:].split(".")[0]) >= 20, "Set NODE_BIN to stable Node 20 or newer.")
    lock = read(DEPENDENCIES / "package-lock.json")["packages"]
    root = Path(os.getenv("PLAYWRIGHT_ROOT", tools / "browser")).resolve()
    modules = root / "node_modules"
    version = read(DEPENDENCIES / "package.json")["dependencies"]["playwright"]
    for name in ("playwright", "playwright-core"):
        spec = file(modules / name / "package.json", f"Run locked npm ci in {root} during setup.")
        require(read(spec)["version"] == lock["node_modules/" + name]["version"] == version,
                f"Install locked Playwright {version} under PLAYWRIGHT_ROOT.")
    entries = [i for i in read(modules / "playwright-core/browsers.json")["browsers"] if i["name"] == "chromium"]
    require(len(entries) == 1, "Restore the Chromium metadata from the Playwright lock.")
    entry = entries[0]
    location = os.getenv("PLAYWRIGHT_BROWSERS_PATH", str(root / "browsers"))
    package = modules / "playwright"
    binary = Path(run(paths["node"], "-e", "console.log(require(process.argv[1]).chromium.executablePath())",
                      package, PLAYWRIGHT_BROWSERS_PATH=location))
    require(f"chromium-{entry['revision']}" in binary.parts and os.access(binary, os.X_OK),
            f"Install Playwright {version} Chromium {entry['revision']} at {location} during setup.")
    info = plistlib.loads((binary.parents[1] / "Info.plist").read_bytes())
    require(info["CFBundleShortVersionString"] == entry["browserVersion"], f"Replace stale Chromium with {entry['browserVersion']}.")
    versions.update(playwright=version, chromium=entry["browserVersion"], revision=entry["revision"])
    paths.update(playwright=package, chromium=binary)


def tools_root():
    return Path(os.getenv("CROSSING_TOOLS", Path.home() / "Library/Developer/Crossing/Tools"))


def interpreter(*flags):
    return Path(run(Path(__file__).with_name("python.sh"), *flags, "--path"))


def scratch(folder, minimum=1):
    """Reject an unusable output root before waiting. Recheck known space on admission."""
    folder = Path(folder)
    require(folder.is_dir() and not folder.is_symlink() and folder.stat().st_uid == os.getuid()
            and os.access(folder, os.W_OK | os.X_OK), f"Expected an owned writable directory: {folder}")
    require(shutil.disk_usage(folder).free >= max(1, minimum),
            f"Insufficient working space at {folder}. Need at least {minimum} bytes.")


def resolve(operation, project=PROJECT, assemblies=None):
    project = Path(project).resolve()
    require(operation in OPERATIONS, f"Unknown operation {operation}")
    require(project.name == "Crossing" and all((project / item).is_file() for item in ("Assets/Core/Duel.cs", "Tests/Checks.csproj", "Assets/Editor/Package.cs")),
            f"Expected the Crossing project, got {project}. Pass --project /path/to/Crossing.")
    tools = tools_root()
    paths, versions = {}, {}
    if operation in ("scenario", "check", "host"):
        dotnet(project, paths, versions, operation == "host")
    if operation in ("native", "host", "profile", "editor", "preflight", "pipeline", "blender", "browser", "sign"):
        require(sys.platform == "darwin" and platform.machine() == "arm64",
                f"{operation} needs the native Apple silicon toolchain.")
    if operation in ("native", "host", "profile"):
        native(paths, versions)
    if operation == "check":
        spelling = interpreter().with_name("codespell")
        paths["codespell"] = executable(spelling, "CODESPELL_BIN")
        require(paths["codespell"].samefile(spelling), f"Use the locked spelling checker at {spelling}.")
        versions["codespell"] = run(paths["codespell"], "--version")
    if operation in ("editor", "preflight", "pipeline"):
        editor(project, paths, versions, operation, assemblies)
    if operation == "pipeline":
        paths["unity"] = executable("unity", "UNITY_CLI", tools / "bin/unity")
        versions["unity"] = run(paths["unity"], "--version", **CLI_ENV)
        require(versions["unity"] == "1.4.0", "Set UNITY_CLI to the qualified Unity CLI 1.4.0 executable.")
    if operation == "blender":
        key = "ATLAS_BLENDER" if "ATLAS_BLENDER" in os.environ else "BLENDER_BIN"
        paths["blender"] = executable("blender", key, tools / "Blender.app/Contents/MacOS/Blender", "/Applications/Blender.app/Contents/MacOS/Blender")
        binary = paths["blender"].resolve()
        arm64(binary)
        # Even --version launches a Blender process, conflicting with the heavy
        # job lock. Use the app's installed metadata outside the render slot.
        app = plistlib.loads(file(binary.parent.parent / "Info.plist", "Set BLENDER_BIN to the Blender app binary.").read_bytes())
        require(app.get("CFBundleIdentifier") == "org.blenderfoundation.blender" and
                app.get("CFBundleExecutable") == binary.name and app.get("CFBundleVersion") == "5.3.1",
                "Set BLENDER_BIN to the qualified Blender 5.3.1 executable.")
        versions["blender"] = app["CFBundleVersion"]
    if operation == "atlas":
        paths["python"] = interpreter("--atlas")
        versions["python"] = run(paths["python"], "-B", "-c", "import platform, numpy, PIL; print(platform.python_version(), numpy.__version__, PIL.__version__)")
    if operation == "browser":
        browser(paths, versions, tools)
    if operation == "uv":
        paths["uv"] = Path(run(Path(__file__).with_name("python.sh"), "--uv"))
        versions["uv"] = run(paths["uv"], "--version")
    if operation == "source":
        # The standalone bottle has no macOS credential helper. Keep its local
        # archive operations separate from the user's normal authenticated Git.
        paths["git"] = executable("git", "GIT_BIN", "/usr/bin/git")
        versions["git"] = run(paths["git"], "--version")
        if sys.platform == "darwin" and paths["git"] == Path("/usr/bin/git"):
            helper = Path(run(paths["git"], "--exec-path")) / "git-credential-osxkeychain"
            require(os.access(helper, os.X_OK), "Restore the Xcode Git helper or select GIT_BIN.")
            paths["git_helper"] = helper
        if (tools / "bin/git").is_file():
            paths["git_local"] = tools / "bin/git"
            versions["git_local"] = run(paths["git_local"], "--version")
    for name in {"profile": ("xctrace",), "media": ("ffmpeg", "ffprobe"), "sign": ("codesign", "ditto", "otool", "file"),
                 "source": ("gh", "bash")}.get(operation, ()):
        paths[name] = executable(name, name.upper() + "_BIN", tools / "bin" / name)
        if operation in ("source", "media"):
            versions[name] = run(paths[name], "-version" if operation == "media" else "--version",
                                 **(GH_ENV if name == "gh" else {})).splitlines()[0]
    return dict(operation=operation, project=str(project), architecture=platform.machine(),
                paths={key: str(value) for key, value in paths.items()}, versions=versions)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=OPERATIONS)
    parser.add_argument("--project", type=Path, default=PROJECT)
    parser.add_argument("--assemblies", type=Path, help="Imported Library/ScriptAssemblies for preflight")
    parser.add_argument("--path", help="Print one path instead of a JSON report")
    args = parser.parse_args()
    try:
        data = resolve(args.operation, args.project, args.assemblies)
        if args.path:
            require(args.path in data["paths"], "Available paths: " + ", ".join(data["paths"]))
            print(data["paths"][args.path])
        else:
            print(json.dumps(data, sort_keys=True))
    except (KeyError, OSError, ValueError, ET.ParseError, plistlib.InvalidFileException, subprocess.SubprocessError) as error:
        parser.exit(2, f"{args.operation}: {error}\n")


if __name__ == "__main__":
    main()
