"""Bind Atlas stages and their explicit code dependencies to reviewed inputs."""
from contextvars import ContextVar
import hashlib
import json
import os
from pathlib import Path
import re
import sys
from types import ModuleType


LOD_READER = "Crossing/Tools/lod.py"

_inputs = ContextVar('atlas_stage_inputs', default=None)


def parse_inputs(encoded):
    inputs = json.loads(encoded)
    if not isinstance(inputs, dict) or not inputs or any(
            not Path(path).is_absolute() or not isinstance(digest, str)
            or not re.fullmatch(r'[0-9a-f]{64}', digest) for path, digest in inputs.items()):
        raise ValueError('Invalid Atlas stage inputs')
    return inputs


def checked_source(path, inputs):
    if str(path) not in inputs:
        raise ValueError(f'Undeclared Atlas stage code {path}')
    if path.resolve(strict=True) != path:
        raise ValueError(f'Linked Atlas stage code {path}')
    source = path.read_bytes()
    if not source or hashlib.sha256(source).hexdigest() != inputs[str(path)]:
        raise ValueError(f'Missing or changed Atlas stage {path}')
    return source


def checked_inputs(path, inputs):
    """Verify the declared code set before effects. Keep the requested bytes for execution."""
    source = checked_source(path, inputs)
    for name in inputs:
        if name != str(path):
            checked_source(Path(name), inputs)
    return source


def _load(path, source):
    """Execute checked bytes with the same source filename and module context as run_path."""
    name = '<run_path>'
    stage = ModuleType(name)
    stage.__file__ = str(path)
    stage.__package__ = ''
    previous = sys.modules.get(name)
    argv0 = sys.argv[0]
    try:
        sys.modules[name] = stage
        sys.argv[0] = stage.__file__
        exec(compile(source, stage.__file__, 'exec', dont_inherit=True), vars(stage))
    finally:
        sys.argv[0] = argv0
        if previous is None:
            sys.modules.pop(name, None)
        else:
            sys.modules[name] = previous
    return stage.__dict__


def comparison_catalogue(root, inputs):
    """Read the planned catalogue, or pin it at the standalone invocation."""
    path = root/LOD_READER
    if inputs is None:
        source = path.read_bytes()
        inputs = {str(path): hashlib.sha256(source).hexdigest()}
    else:
        source = checked_inputs(path, inputs)
    return _load(path, source)['read'](root), inputs


def load_stage_code(path):
    """Load one declared dependency within the current Atlas stage invocation."""
    inputs = _inputs.get()
    if inputs is None:
        raise ValueError('Load stage dependencies through a reviewed Atlas case')
    path = Path(os.path.abspath(path))
    return _load(path, checked_source(path, inputs))


def run_stage(path, source, root, asset, lod, inputs):
    prior_path = sys.path.copy()
    token = _inputs.set(inputs)
    try:
        sys.path.insert(0, str(path.parent))
        _load(path, source)['stage'](root, asset, lod)
    finally:
        sys.path[:] = prior_path
        _inputs.reset(token)
