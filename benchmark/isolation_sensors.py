"""Darwin host counters and owned player usage. No subprocesses or process lists."""
import ctypes as c
import errno
from functools import cache
import math
import os
import struct
import sys
import time

MIB = 1 << 20


def _require(ok, counter):
    if not ok:
        raise OSError(f"Unavailable Darwin counter: {counter}")


@cache
def _system():
    _require(sys.platform == 'darwin', 'system')
    lib = c.CDLL(None, use_errno=True)
    lib.sysctlbyname.argtypes = [c.c_char_p, c.c_void_p, c.POINTER(c.c_size_t), c.c_void_p, c.c_size_t]
    lib.mach_host_self.restype = c.c_uint32
    return lib


def _sysctl(name):
    data = c.create_string_buffer(256)
    size = c.c_size_t(len(data))
    _require(_system().sysctlbyname(name.encode(), data, c.byref(size), None, 0) == 0 and
             0 < size.value <= len(data), name)
    return data[:size.value]


def _uint(name):
    data = _sysctl(name)
    _require(len(data) in (4, 8), name)
    return int.from_bytes(data, sys.byteorder)


class _Usage(c.Structure):
    # Darwin sys/resource.h, struct rusage_info_v0. RSS alone misses
    # compressed memory and allocations charged outside the process heap.
    _fields_ = [('uuid', c.c_uint8 * 16)] + [
        (field, c.c_uint64) for field in (
            'user', 'system', 'idle', 'interrupt', 'pageins', 'wired',
            'resident', 'footprint', 'started', 'exited')]


def player_memory(pid):
    """Read only the task we launched. Never use a process name to find it."""
    lib = _system()
    info = _Usage()
    if lib.proc_pid_rusage(pid, 0, c.byref(info)) != 0:
        code = c.get_errno() or errno.EIO
        raise OSError(code, 'Unavailable Darwin player accounting')
    level = _uint('kern.memorystatus_vm_pressure_level')
    _require(level in (1, 2, 4), 'memory pressure')
    free = c.c_uint32()
    _require(lib.memorystatus_get_level(c.byref(free)) == 0 and free.value <= 100, 'memory')
    return dict(footprint=info.footprint, resident=info.resident, started=info.started,
                exited=info.exited, pressure=level, available_pct=free.value)


def hardware() -> dict:
    """Calibration identity shared by equivalent Macs, independent of user or boot."""
    def text(name):
        return _sysctl(name).rstrip(b'\0').decode('ascii')

    result = dict(cpu_count=_uint('hw.logicalcpu'), cpu_model=text('machdep.cpu.brand_string'),
                  memory_mib=_uint('hw.memsize') // MIB, model=text('hw.model'),
                  system=text('kern.ostype'), build=text('kern.osversion'), arch=text('hw.machine'))
    _require(all(result.values()), 'hardware')
    try:
        result['gpu_cores'] = sum(_statistics(b'AGXAccelerator', b'gpu-core-count'))
    except OSError:
        result['gpu_cores'] = None
    return result


def _memory_and_ticks():
    lib = _system()
    host = lib.mach_host_self()
    _require(host, 'host')
    try:
        # mach/host_info.h HOST_CPU_LOAD_INFO, HOST_VM_INFO64. The kernel reports
        # counts in 32-bit words, with later revisions appending VM fields.
        ticks = (c.c_uint32 * 4)()
        vm = (c.c_uint32 * 128)()
        n = c.c_uint32(len(ticks))
        _require(lib.host_statistics(host, 3, ticks, c.byref(n)) == 0 and n.value == 4, 'cpu')
        n.value = len(vm)
        _require(lib.host_statistics64(host, 4, vm, c.byref(n)) == 0 and n.value >= 36, 'vm')
    finally:
        lib.mach_port_deallocate(c.c_uint32.in_dll(lib, 'mach_task_self_'), host)

    # Same availability signal as memory_pressure -Q. It is not a page count.
    free = c.c_uint32()
    _require(hasattr(lib, 'memorystatus_get_level') and
             lib.memorystatus_get_level(c.byref(free)) == 0 and free.value <= 100, 'memory')
    # vm_statistics64 rev1. Count physical pages consumed by the compressor,
    # not the larger number of logical pages stored in it. Exclude file cache.
    wired, purgeable, compressed, anonymous = vm[3], vm[22], vm[32], vm[35]
    used = wired + compressed + max(0, anonymous - purgeable)
    unit = os.sysconf('SC_PAGESIZE') / MIB
    _require(used > 0 and unit > 0 and sum(ticks), 'vm/cpu')
    return dict(_ticks=list(ticks), used_mib=used * unit, compressed_mib=compressed * unit,
                memory_free_pct=free.value)


@cache
def _registry():
    # Limit reads to the requested numbers. Never enumerate unrelated properties.
    def framework(name):
        return c.CDLL(f'/System/Library/Frameworks/{name}.framework/{name}')

    io, cf = framework('IOKit'), framework('CoreFoundation')
    ptr, port = c.c_void_p, c.c_uint32
    io.IOServiceMatching.argtypes = [c.c_char_p]
    io.IOServiceMatching.restype = ptr
    io.IOServiceGetMatchingServices.argtypes = [port, ptr, c.POINTER(port)]
    io.IOIteratorNext.argtypes = [port]
    io.IOIteratorNext.restype = port
    io.IOObjectRelease.argtypes = [port]
    io.IORegistryEntryCreateCFProperty.argtypes = [port, ptr, ptr, port]
    io.IORegistryEntryCreateCFProperty.restype = ptr
    cf.CFStringCreateWithCString.argtypes = [ptr, c.c_char_p, port]
    cf.CFStringCreateWithCString.restype = ptr
    cf.CFDictionaryGetValue.argtypes = [ptr, ptr]
    cf.CFDictionaryGetValue.restype = ptr
    cf.CFGetTypeID.argtypes = [ptr]
    cf.CFGetTypeID.restype = cf.CFNumberGetTypeID.restype = cf.CFDictionaryGetTypeID.restype = c.c_ulong
    cf.CFNumberGetValue.argtypes = [ptr, c.c_long, ptr]
    cf.CFNumberGetValue.restype = c.c_bool
    cf.CFRelease.argtypes = [ptr]
    cf.CFRelease.restype = None
    return io, cf


def _statistics(driver, prop, *keys):
    io, cf = _registry()
    iterator = c.c_uint32()
    match = io.IOServiceMatching(driver)
    # IOServiceGetMatchingServices consumes the matching dictionary.
    _require(match and io.IOServiceGetMatchingServices(0, match, c.byref(iterator)) == 0, driver)
    names, result = [], []
    try:
        for key in (prop, *keys):
            name = cf.CFStringCreateWithCString(None, key, 0x08000100)  # UTF-8
            _require(name, key)
            names.append(name)
        while entry := io.IOIteratorNext(iterator):
            try:
                stats = io.IORegistryEntryCreateCFProperty(entry, names[0], None, 0)
            finally:
                io.IOObjectRelease(entry)
            _require(stats, prop)
            try:
                if keys:
                    _require(cf.CFGetTypeID(stats) == cf.CFDictionaryGetTypeID(), prop)
                total = 0
                for name in names[1:] or [None]:
                    number = cf.CFDictionaryGetValue(stats, name) if name else stats
                    value = c.c_int64()
                    _require(number and cf.CFGetTypeID(number) == cf.CFNumberGetTypeID() and
                             cf.CFNumberGetValue(number, 4, c.byref(value)) and value.value >= 0, prop)
                    total += value.value
                result.append(total)
            finally:
                cf.CFRelease(stats)
    finally:
        io.IOObjectRelease(iterator)
        for name in names:
            cf.CFRelease(name)
    _require(result, driver)
    return result


def _read():
    data = _memory_and_ticks()
    data.update(_ns=time.monotonic_ns(), _disk_ns=None, _disks=None,
                swap_mib=None, pressure_level=None, gpu_busy_pct=None)
    try:
        swap = _sysctl('vm.swapusage')  # sys/sysctl.h xsw_usage, bytes
        _require(len(swap) == 32, 'swap')
        total, _, used, _, _ = struct.unpack('=QQQII', swap)
        _require(used <= total, 'swap')
        data['swap_mib'] = used / MIB
    except OSError:
        pass
    try:
        level = _uint('kern.memorystatus_vm_pressure_level')
        if level in (1, 2, 4):  # normal, warning, critical
            data['pressure_level'] = level
    except OSError:
        pass
    try:
        disks = _statistics(b'IOBlockStorageDriver', b'Statistics',
                            b'Total Time (Read)', b'Total Time (Write)')
        data.update(_disk_ns=sum(disks), _disks=len(disks))
    except OSError:
        pass
    try:
        gpu = max(_statistics(b'AGXAccelerator', b'PerformanceStatistics', b'Device Utilization %'))
        if gpu <= 100:
            data['gpu_busy_pct'] = gpu
    except OSError:
        pass
    return data


def _valid_history(previous):
    def amount(x):
        return type(x) in (float, int) and 0 <= x < 2**64 and math.isfinite(x)

    if not isinstance(previous, dict):
        return False
    ticks = previous.get('_ticks')
    return (type(previous.get('_ns')) is int and isinstance(ticks, list) and len(ticks) == 4
            and all(type(t) is int and 0 <= t < 2**32 for t in ticks)
            and amount(previous.get('compressed_mib'))
            and (previous.get('swap_mib') is None or amount(previous['swap_mib']))
            and all(previous.get(k) is None or (type(previous[k]) is int and previous[k] >= 0)
                    for k in ('_disk_ns', '_disks')))


def sample(previous: dict | None = None) -> dict:
    """Pass the whole returned object back after ~1s, including through JSON.

    Require ready and not degraded before adaptive admission. Missing CPU or VM
    raises OSError. Optional GPU absence is reported as None. Bootstrap again
    after a pause, clock reset, stale history, or wrapped CPU tick counter.
    """
    data = _read()
    data.update(ready=False, cpu_busy_pct=None, disk_busy_pct=None,
                compressed_growth_mib_s=None, swap_growth_mib_s=None)
    unavailable = [k for k in ('swap_mib', 'pressure_level', '_disk_ns') if data[k] is None]
    data.update(degraded=bool(unavailable), unavailable=unavailable)
    if not _valid_history(previous):
        return data
    ns = data['_ns'] - previous['_ns']
    deltas = [v - old for v, old in zip(data['_ticks'], previous['_ticks'], strict=True)]
    if not 0 < ns <= 5_000_000_000 or min(deltas) < 0 or sum(deltas) <= 0:
        return data
    data['compressed_growth_mib_s'] = (data['compressed_mib'] - previous['compressed_mib']) * 1e9 / ns
    data.update(ready=True, cpu_busy_pct=100 * (sum(deltas) - deltas[2]) / sum(deltas))
    if data['swap_mib'] is not None and previous.get('swap_mib') is not None:
        data['swap_growth_mib_s'] = (data['swap_mib'] - previous['swap_mib']) * 1e9 / ns
    elif data['swap_mib'] is not None:
        unavailable.append('swap_growth_mib_s')
    # IOBlockStorageDriver counts cumulative service ns. Concurrent reads and
    # writes can overlap, so this is a conservative capped disk activity proxy.
    if (data['_disk_ns'] is not None and data['_disks'] is not None and data['_disks'] == previous.get('_disks') and
            previous.get('_disk_ns') is not None and data['_disk_ns'] >= previous['_disk_ns']):
        data['disk_busy_pct'] = min(100, (data['_disk_ns'] - previous['_disk_ns']) * 100 / ns)
    elif data['_disk_ns'] is not None:
        unavailable.append('disk_busy_pct')
    data['degraded'] = bool(unavailable)
    return data
