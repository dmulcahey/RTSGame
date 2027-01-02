"""Use the selected SDK and the project's evaluated inputs for headless builds."""
import hashlib
import json
import os
from pathlib import Path
import subprocess

import projections
import toolchain


# Query the SDK's evaluated values. Environment variables can supply MSBuild
# defaults without changing a single project file or the Release label.
BUILD_PROPERTIES = (
    "TargetPath", "Configuration", "TargetFramework", "NETCoreSdkVersion", "DefineConstants",
    "LangVersion", "RuntimeIdentifier", "PlatformTarget", "Optimize", "CheckForOverflowUnderflow",
    "Deterministic", "DebugType", "DebugSymbols", "ContinuousIntegrationBuild", "Features",
    "Nullable", "UseAppHost", "PublishAot", "OptimizationPreference", "IlcOptimizationPreference",
    "InvariantGlobalization", "StripSymbols", "StackTraceSupport",
    "RollForward", "SelfContained", "EnableDynamicLoading", "UserRuntimeConfig",
    "GenerateRuntimeConfigurationFiles", "GenerateRuntimeConfigDevFile",
    "GenerateProbingPathsToRuntimeConfigDevFile", "EnableHotReloadInRuntimeConfigDevFile",
    "AlwaysIncludeCoreFrameworkInRuntimeConfig", "MicrosoftNETPlatformLibrary",
    "RuntimeFrameworkVersion", "TargetLatestRuntimePatch",
)


def sdk(project):
    tools = toolchain.resolve("scenario", project)
    # Descendants include the managed suite registry and native apphosts.
    # This affects this CLI invocation and its children only.
    root = tools["paths"]["dotnet_root"]
    os.environ["DOTNET_ROOT"] = root
    if os.environ.get("PATH", "").split(os.pathsep, 1)[0] != root:
        os.environ["PATH"] = root + os.pathsep + os.environ["PATH"]
    return tools


def inputs(project, spec, profile, tools, env=None, artifacts=None, *, restore=False, properties=(),
           projection_inputs=None):
    """Expand globs, imports and defines the same way that compilation does."""
    command = [tools["paths"]["dotnet"], "msbuild", spec, "-nologo",
               "-p:Configuration=" + profile, "-p:NuGetAudit=false", *properties,
               "-getProperty:" + ",".join(BUILD_PROPERTIES),
               "-getItem:Compile,EmbeddedResource,AdditionalFiles,Analyzer,ProjectReference,PackageReference,"
               "RuntimeHostConfigurationOption,AdditionalProbingPath"]
    if artifacts:
        command.append("-p:ArtifactsPath=" + str(artifacts))
    if restore:
        # A query alone skips restore, even with -restore. GetTargetPath
        # reevaluates the restored SDK imports without running the compiler.
        command.extend(["-restore", "-target:GetTargetPath", "-v:q"])
    result = subprocess.run(command, cwd=project, timeout=240 if restore else 60, capture_output=True, env=env, text=True)
    if result.returncode:
        raise ValueError((result.stderr or result.stdout or "MSBuild evaluation failed").strip()[:1024])
    data = json.loads(result.stdout)
    actual = data["Properties"]
    expected = {"Deterministic": "true", "CheckForOverflowUnderflow": "false"}
    if profile == "Release":
        expected["Optimize"] = "true"
    for key, value in expected.items():
        if actual.get(key, "").lower() != value:
            raise ValueError(f"Unexpected {profile} {key} for {spec.name}. Check MSBuild environment and project overrides.")
    items = data["Items"]
    if items.pop("ProjectReference") or items.pop("PackageReference"):
        raise ValueError(f"{spec} has external dependencies. Extend validation before reusing this build.")
    # Follow Microsoft.NET.Sdk.targets' _GenerateRuntimeConfigurationFilesInputCache.
    # These ordered items are settings, not source paths. Omit raw options,
    # home directories and the SDK's synthetic file metadata from receipts.
    for name, keys in (("RuntimeHostConfigurationOption", ("Identity", "Value")),
                       ("AdditionalProbingPath", ("Identity",))):
        values = [[row.get(key, "") for key in keys] for row in items.pop(name)]
        actual[name] = hashlib.sha256(json.dumps(values).encode()).hexdigest()
    files = {spec, *(Path(i["FullPath"]) for group in items.values() for i in group)}
    # The SDK defaults this property to an absolute path even when absent.
    # Existing templates belong to the normal project-relative file digest.
    template = actual.pop("UserRuntimeConfig")
    if template and (spec.parent / template).exists():
        files.add(spec.parent / template)
    for folder in (spec.parent, project, project.parent):
        for pattern in ("*.props", "*.targets", "global.json", ".editorconfig"):
            files.update(folder.glob(pattern))
    # Validate presentation as well. Only code used by this target belongs in
    # its compiler key, so a cosmetic override need not rebuild the simulation.
    readers = {}
    source_seal = projection_inputs.get("source_seal") if projection_inputs is not None else None
    observation = {} if projection_inputs is None else dict(observed_readers=readers, source_seal=source_seal)
    proof, _ = projections.check(project, **observation)
    consumer = "server" if spec.parent.name == "Server" else "tests"
    for output, row in proof["outputs"].items():
        if consumer in row["consumers"] and project.parent / output not in files:
            raise ValueError(f"{spec.stem} is missing its projected dependency {output}")
    for key in ("dotnet", "csc"):
        files.add(Path(tools["paths"][key]))
    source = dict(profile=actual,
                  files={os.path.relpath(p, project): projections.digest(p) for p in sorted(files)})
    if projection_inputs is not None:
        consumed = {key: row["sha256"] for key, row in proof["outputs"].items()
                    if consumer in row["consumers"]}
        projection_inputs.update(inputs=proof["inputs"] | consumed,
                                 admission=readers | {key: row["sha256"] for key, row in proof["outputs"].items()})
    return source


FIELD_FIXTURE = "CROSSING_FIELD_FIXTURE"


def host_layout(project, *, field_pressure=False):
    """Output folder, receipt, restore and evaluation paths. The staged
    field-pressure diagnostic never shares a path with the player host."""
    if type(field_pressure) is not bool:
        raise ValueError("Expected an explicit host variant")
    tools = project/"Builds/Tools"
    if field_pressure:
        return (project/"Builds/PressureHost", tools/"pressure-host.json",
                tools/"pressure-host-restore", tools/"pressure-host-evaluation")
    return project/"Builds/Host", tools/"native-host.json", tools/"host-restore", tools/"host-evaluation"


def host_properties(project, *, field_pressure=False):
    # Use the same NuGet imports for fresh private intermediates and later
    # read-only verification. MSBuild appends the project filename directly.
    # The variant is always an explicit global property, which overrides any
    # same-named environment variable.
    extensions = host_layout(project, field_pressure=field_pressure)[2]
    if extensions.resolve() != extensions:
        raise ValueError("Expected local host restore inputs")
    return ["-p:MSBuildProjectExtensionsPath=" + str(extensions) + os.sep, "-p:_IsPublishing=true",
            "-p:CrossingFieldPressure=" + str(field_pressure).lower()]


def host_inputs(project, *, restore=False, artifacts=None, field_pressure=False):
    tools = toolchain.resolve("host", project)
    paths = tools["paths"]
    artifacts = artifacts or host_layout(project, field_pressure=field_pressure)[3]
    source = inputs(project, project/"Server/CrossingServer.csproj", "Release", tools,
                    artifacts=artifacts, restore=restore,
                    properties=host_properties(project, field_pressure=field_pressure))
    # The evaluated compiler symbols must match the requested variant exactly.
    symbols = {symbol.strip() for symbol in source["profile"]["DefineConstants"].split(";")}
    if (FIELD_FIXTURE in symbols) != field_pressure:
        raise ValueError(f"Evaluated host symbols do not match the requested variant (field_pressure={field_pressure})")
    if field_pressure:
        source["variant"] = "field-pressure-staged"
    target = Path(source["profile"]["TargetPath"])
    source["profile"]["TargetPath"] = str(target.relative_to(artifacts))
    source["versions"] = tools["versions"]
    source["native"] = {
        key: [path, projections.digest(Path(path).resolve(strict=True))]
        for key, path in paths.items() if key in ("ilc", "clang") or path.endswith(".a")}
    source["appleSdk"] = paths["macos_sdk"]
    for name in ("managed.py", "host.sh", "toolchain.py"):
        source["files"]["Tools/"+name] = projections.digest(project/"Tools"/name)
    source["environment"] = {key: os.environ.get(key) for key in (
        "DEVELOPER_DIR", "SDKROOT", "MACOSX_DEPLOYMENT_TARGET", "DOTNET_ROLL_FORWARD")}
    return source, paths


def host_matches(project, source, *, field_pressure=False):
    output, receipt, _, _ = host_layout(project, field_pressure=field_pressure)
    binary = output/"CrossingServer"
    try:
        if (binary.resolve(strict=True) != binary or receipt.resolve(strict=True) != receipt
                or not receipt.is_file()):
            return False
        record = toolchain.read(receipt)
        return (os.access(binary, os.X_OK) and record["source"] == source
                and record["binary"] == projections.digest(binary))
    except (KeyError, ValueError, TypeError, OSError):
        return False


def require_host(project, *, field_pressure=False):
    if not host_matches(project, host_inputs(project, field_pressure=field_pressure)[0],
                        field_pressure=field_pressure):
        option = " --field-pressure-staged" if field_pressure else ""
        raise ValueError(f"Missing or stale native host. Run Tools/host.sh{option} on these sources before native checks.")


def publish(project, *, field_pressure=False):
    """Publish a fresh native executable only when its actual inputs changed."""
    import tempfile
    import sys
    sys.path.insert(0, str(project.parent/"benchmark"))
    import isolation
    isolation.owned("managed")
    source, paths = host_inputs(project, field_pressure=field_pressure)
    if host_matches(project, source, field_pressure=field_pressure):
        print("Native host unchanged")
        return
    output, receipt, _, _ = host_layout(project, field_pressure=field_pressure)
    cache = receipt.parent
    for folder in (output, cache):
        if folder.is_symlink() or not folder.resolve().is_relative_to(project):
            raise ValueError("Expected local host output directories")
        folder.mkdir(parents=True, exist_ok=True)
    # Private intermediates keep old object files and stale archive links out
    # of a rebuild. Never publish an unverified or partially written helper.
    with tempfile.TemporaryDirectory(prefix=".publish-", dir=cache) as tmp:
        stage = Path(tmp)
        source, paths = host_inputs(project, restore=True, artifacts=stage/"artifacts",
                                    field_pressure=field_pressure)
        libraries = stage/"lib"
        libraries.mkdir()
        for path, _ in source["native"].values():
            if path.endswith(".a"):
                (libraries/Path(path).name).symlink_to(path)
        env = dict(os.environ, DOTNET_ROOT=paths["dotnet_root"], LIBRARY_PATH=str(libraries),
                   DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_USE_MSBUILD_SERVER="0")
        command = [paths["dotnet"], "publish", "Server/CrossingServer.csproj", "-c", "Release",
                   "--artifacts-path", stage/"artifacts", "--output", stage/"published",
                   "--no-restore", "--disable-build-servers", "-p:NuGetAudit=false",
                   "-p:UseSharedCompilation=false", *host_properties(project, field_pressure=field_pressure)]
        isolation.command(command, env=env, cwd=project, check=True, timeout=900)
        binary = stage/"published/CrossingServer"
        toolchain.arm64(binary)
        links = toolchain.run("/usr/bin/otool", "-L", binary)
        if "/opt/homebrew" in links or not os.access(binary, os.X_OK):
            raise ValueError("Native host is not a standalone executable")
        if host_inputs(project, field_pressure=field_pressure)[0] != source:
            raise ValueError("Host inputs changed during publish. Retry on a sealed source.")
        data = dict(source=source, binary=projections.digest(binary))
        (stage/"receipt.json").write_text(json.dumps(data, sort_keys=True))
        symbols = binary.with_suffix(".dSYM")
        destination = output/symbols.name
        if destination.is_symlink():
            raise ValueError("Refusing linked symbol output")
        if destination.exists():
            os.replace(destination, stage/"previous.dSYM")
        if symbols.is_dir():
            os.replace(symbols, destination)
        os.replace(binary, output/binary.name)
        os.replace(stage/"receipt.json", receipt)
        print(links.replace(str(binary), str(output/binary.name)))


if __name__ == "__main__":
    import sys
    try:
        action, *option = sys.argv[1:] or [""]
        if action not in ("verify-host", "publish-host") or option not in ([], ["--field-pressure-staged"]):
            sys.exit("Expected verify-host or publish-host, optionally with --field-pressure-staged")
        staged = option == ["--field-pressure-staged"]
        (require_host if action == "verify-host" else publish)(toolchain.PROJECT, field_pressure=staged)
    except (ValueError, OSError, KeyError, subprocess.SubprocessError) as exc:
        sys.exit(f"Native helper: {exc}")
