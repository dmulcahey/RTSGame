"""Use the selected SDK and the project's evaluated inputs for headless builds."""
import json
import os
from pathlib import Path
import subprocess

import projections
import toolchain


def sdk(project):
    tools = toolchain.resolve("scenario", project)
    # Descendants include the managed suite registry and native apphosts.
    # This affects this CLI invocation and its children only.
    root = tools["paths"]["dotnet_root"]
    os.environ["DOTNET_ROOT"] = root
    if os.environ.get("PATH", "").split(os.pathsep, 1)[0] != root:
        os.environ["PATH"] = root + os.pathsep + os.environ["PATH"]
    return tools


def inputs(project, spec, profile, tools, env=None, artifacts=None):
    """Expand globs, imports and defines the same way that compilation does."""
    command = [tools["paths"]["dotnet"], "msbuild", spec, "-nologo",
               "-p:Configuration=" + profile,
               "-getProperty:TargetPath,Configuration,TargetFramework,NETCoreSdkVersion,DefineConstants,LangVersion,RuntimeIdentifier,PlatformTarget",
               "-getItem:Compile,EmbeddedResource,AdditionalFiles,Analyzer,ProjectReference,PackageReference"]
    if artifacts:
        command.append("-p:ArtifactsPath=" + str(artifacts))
    result = subprocess.run(command, cwd=project, timeout=60, capture_output=True, env=env, text=True)
    if result.returncode:
        raise ValueError((result.stderr or result.stdout or "MSBuild evaluation failed").strip()[:1024])
    data = json.loads(result.stdout)
    items = data["Items"]
    if items.pop("ProjectReference") or items.pop("PackageReference"):
        raise ValueError(f"{spec} has external dependencies. Extend validation before reusing this build.")
    files = {spec, *(Path(i["FullPath"]) for group in items.values() for i in group)}
    for folder in (spec.parent, project, project.parent):
        for pattern in ("*.props", "*.targets", "global.json", ".editorconfig"):
            files.update(folder.glob(pattern))
    # Validate presentation as well. Only code used by this target belongs in
    # its compiler key, so a cosmetic override need not rebuild the simulation.
    proof, _ = projections.check(project)
    consumer = "server" if spec.parent.name == "Server" else "tests"
    for output, row in proof["outputs"].items():
        if consumer in row["consumers"] and project.parent / output not in files:
            raise ValueError(f"{spec.stem} is missing its projected dependency {output}")
    for key in ("dotnet", "csc"):
        files.add(Path(tools["paths"][key]))
    return dict(profile=data["Properties"],
                files={os.path.relpath(p, project): projections.digest(p) for p in sorted(files)})
