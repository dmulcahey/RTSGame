"""Submit bounded, independent calls. Only isolation.slot admits actual work."""
import argparse
from contextlib import contextmanager, suppress
from itertools import count
import multiprocessing as mp
from multiprocessing.connection import wait
import os
import signal
import threading
import time
import traceback

import isolation


DEFAULT_WAIT = 600
MEASURE_WAIT = 1800
MAX_WAIT = 86400


def add_wait(parser, *, measurements=False):
    def seconds(text):
        value = float(text)
        if not 0 <= value <= MAX_WAIT:
            raise argparse.ArgumentTypeError(f"Choose a queue wait from 0 to {MAX_WAIT} seconds")
        return value

    defaults = str(DEFAULT_WAIT)
    if measurements:
        defaults += f", {MEASURE_WAIT} for measurements"
    parser.add_argument("--wait", type=seconds, metavar="SECONDS",
                        default=None if measurements else DEFAULT_WAIT,
                        help=f"Maximum wait per queue admission (0 to {MAX_WAIT} seconds, default {defaults})")


def jobs(text):
    value = int(text)
    if value < 1:
        raise ValueError("Choose a positive submission count")
    return value


def limit(requested, *, host=None):
    host = isolation.hardware() if host is None else host
    ceiling = max(1, isolation.capacity(host, *isolation.COST.values()))
    inherited = os.environ.get("CROSSING_MAX_JOBS")
    if inherited is not None:
        ceiling = min(ceiling, jobs(inherited))
    return ceiling if requested is None else min(ceiling, jobs(requested))


def width(requested, *resources):
    """Bound submissions by the requested classes and the shared host budget."""
    if isolation._inherited() and isolation._authenticate()["resource"] != "calibration":
        # Only calibration admits each child separately. A measurement or
        # ordinary reservation cannot be multiplied by a nested runner.
        return 1
    if not resources:
        return 1
    profile = isolation.load_profile()
    host = profile["hardware"]
    costs = []
    count = 0
    for name in set(resources):
        row = profile["resources"].get(name, {})
        cost = isolation._cost(name, row.get("workers", isolation.WORKERS.get(name)))
        costs.append(cost)
        count += min(row.get("limit", isolation.INITIAL[name]), isolation.capacity(host, cost))
    return min(max(1, count), max(1, isolation.capacity(host, *costs)), limit(requested, host=host))


@contextmanager
def _cancel_on_signal():
    def stop(number, frame):
        raise SystemExit(128 + number)

    saved = {}
    try:
        if threading.current_thread() is threading.main_thread():
            for number in (signal.SIGTERM, signal.SIGHUP):
                saved[number] = signal.signal(number, stop)
        yield
    finally:
        for number, old in saved.items():
            signal.signal(number, old)


def _call(send, fn, item):
    with send, _cancel_on_signal():
        try:
            response = True, fn(item)
        except BaseException as error:
            error.add_note(traceback.format_exc())
            response = False, error
        # On cancellation the owner has closed its end and is joining us.
        with suppress(BrokenPipeError):
            send.send(response)


def _retire(pending):
    # A worker can itself be running a batch. Give it time to release its
    # children and reservations before reaping it. Never signal a shared group.
    for reader, (_, child) in pending.items():
        reader.close()
        if child.is_alive():
            child.terminate()
    deadline = time.monotonic() + 10
    for _, child in pending.values():
        child.join(max(0, deadline - time.monotonic()))
        if child.is_alive():
            child.kill()
            child.join()
        child.close()


def completed(fn, items, width):
    """Yield (input position, result) as calls finish. Use module-level functions.

    Supply an iterable, or a callback that returns the next ready item or None.
    A callback is queried again after completions while calls remain in flight.
    Positions for that mode follow submission order.

    Spawn keeps the scheduler's lease environment, subprocess groups and signal
    handlers local to each call. A disposable process cannot return to a pool
    queue after catching an interruption inside a nested subprocess guard.
    This iterator neither takes a lease nor changes the order of its inputs.
    """
    width = jobs(width)
    pending = {}
    if callable(items):
        positions = count()
        def pull():
            item = items()
            if item is not None:
                return next(positions), item
    else:
        source = enumerate(items)
        def pull():
            return next(source, None)
    if width == 1:
        while (entry := pull()) is not None:
            index, item = entry
            yield index, fn(item)
        return
    context = mp.get_context("spawn")
    with _cancel_on_signal():
        try:
            while True:
                while len(pending) < width and (entry := pull()) is not None:
                    index, item = entry
                    reader, send = context.Pipe(duplex=False)
                    child = context.Process(target=_call, args=(send, fn, item))
                    with send:
                        child.start()
                        pending[reader] = index, child
                if not pending:
                    return
                for reader in wait(pending):
                    index, child = pending[reader]
                    try:
                        success, value = reader.recv()
                    except EOFError:
                        raise RuntimeError(f"Submission {index} exited without a result") from None
                    child.join()
                    if child.exitcode:
                        raise RuntimeError(f"Submission {index} exited with {child.exitcode}")
                    del pending[reader]
                    child.close()
                    reader.close()
                    if not success:
                        raise value
                    yield index, value
        finally:
            _retire(pending)
