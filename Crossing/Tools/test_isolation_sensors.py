"""Darwin sampler arithmetic, missing permissions and reset handling. No live locks."""
import json
from pathlib import Path
import struct
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'benchmark'))
import isolation_sensors as sensors


def point(second=1, **changes):
    snapshot = dict(_ticks=[second*10, second*20, second*70, 0], _ns=second*10**9,
                    _disks=2, _disk_ns=second*125_000_000, compressed_mib=second*20,
                    swap_mib=second*3, memory_free_pct=58, pressure_level=1, used_mib=15000,
                    gpu_busy_pct=31)
    snapshot.update(changes)
    return snapshot


def read(previous, second=2, **changes):
    with patch.object(sensors, '_read', return_value=point(second, **changes)):
        return json.loads(json.dumps(sensors.sample(previous), allow_nan=False))


class Counters(unittest.TestCase):
    def test_first_sample_and_persisted_interval(self):
        first = read(None, 1)
        self.assertFalse(first['ready'])
        for field in ('cpu_busy_pct', 'disk_busy_pct', 'compressed_growth_mib_s', 'swap_growth_mib_s'):
            self.assertIsNone(first[field])
        second = read(first, 3)
        self.assertTrue(second['ready'])
        self.assertFalse(second['degraded'])
        self.assertEqual(second['cpu_busy_pct'], 30)
        self.assertEqual(second['disk_busy_pct'], 12.5)
        self.assertEqual(second['compressed_growth_mib_s'], 20)
        self.assertEqual(second['swap_growth_mib_s'], 3)
        self.assertEqual(first['compressed_mib'], 20)

    def test_fractional_interval_and_overlapping_disk_io(self):
        changed = read(point(), _ns=1_500_000_000, _disk_ns=10**9, compressed_mib=10)
        self.assertEqual(changed['compressed_growth_mib_s'], -20)
        self.assertEqual(changed['swap_growth_mib_s'], 6)
        self.assertEqual(changed['disk_busy_pct'], 100)

    def test_stale_or_invalid_input_bootstraps_then_recovers(self):
        for before in (point(2), point(3), point(_ns=-10**10), point(_ticks=[2**32-1, 0, 0, 0]),
                       point(_ticks=[0]), point(compressed_mib=float('nan')), point(_disk_ns='bad'),
                       point(swap_mib=-1), point(_ns=None), {}, 'bad'):
            with self.subTest(before=before):
                now = read(before)
                self.assertFalse(now['ready'])
                self.assertTrue(read(now, 3)['ready'])

    def test_disk_counter_reset_or_mount_change(self):
        for before in (point(_disk_ns=10**9), point(_disks=3), point(_disk_ns=None, _disks=None)):
            now = read(before)
            self.assertTrue(now['degraded'])
            self.assertIsNone(now['disk_busy_pct'])
            self.assertFalse(read(now, 3)['degraded'])

    def test_sandbox_and_recovery_wait_for_swap_history(self):
        restricted = read(point(), swap_mib=None, pressure_level=None)
        self.assertTrue(restricted['ready'])
        self.assertTrue(restricted['degraded'])
        self.assertIsNone(restricted['swap_growth_mib_s'])
        self.assertEqual(restricted['memory_free_pct'], 58)
        restored = read(restricted, 3)
        self.assertTrue(restored['degraded'])
        self.assertIn('swap_growth_mib_s', restored['unavailable'])
        self.assertFalse(read(restored, 4)['degraded'])

    def test_only_gpu_is_optional(self):
        self.assertFalse(read(point(), gpu_busy_pct=None)['degraded'])
        for field in ('swap_mib', 'pressure_level', '_disk_ns'):
            now = read(point(), **{field: None})
            self.assertTrue(now['degraded'])
            self.assertIn(field, now['unavailable'])
        with patch.object(sensors, '_memory_and_ticks', side_effect=OSError('missing vm/cpu')):
            with self.assertRaises(OSError):
                sensors.sample(None)

    def test_native_counter_denial_is_explicit(self):
        with patch.object(sensors, '_memory_and_ticks', return_value={}), \
                patch.object(sensors, '_sysctl', side_effect=PermissionError), \
                patch.object(sensors, '_statistics', side_effect=OSError):
            first = sensors.sample()
        self.assertTrue(first['degraded'])
        self.assertIsNone(first['gpu_busy_pct'])
        self.assertEqual(set(first['unavailable']), {'pressure_level', 'swap_mib', '_disk_ns'})

    def test_vm_swap_units_and_sensor_bounds(self):
        swap = struct.pack('=QQQII', 4*sensors.MIB, sensors.MIB, 3*sensors.MIB, 16384, 1)
        with patch.object(sensors, '_memory_and_ticks', return_value={}), \
                patch.object(sensors, '_sysctl', side_effect=[swap, struct.pack('=I', 2)]), \
                patch.object(sensors, '_statistics', side_effect=[[5, 7], [101]]):
            record = sensors.sample()
        self.assertEqual(record['swap_mib'], 3)
        self.assertEqual(record['pressure_level'], 2)
        self.assertIsNone(record['gpu_busy_pct'])
        self.assertEqual(record['_disk_ns'], 12)


if __name__ == '__main__':
    unittest.main()
