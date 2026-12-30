"""Host checks for Blender history removal. No editor or master writes."""
from compression import zstd
from pathlib import Path
import struct
import tempfile
from types import SimpleNamespace
import unittest

import portable


class PortableTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Use the production writer's embedded schema with tiny synthetic blocks.
        data = Path(__file__).with_name('Cutwater.blend').read_bytes()
        if not data.startswith(b'BLENDER'):
            data = zstd.decompress(data)
        cls.header = data[:17]
        cls.trailer = data[data.rindex(b'SDNANAME') - 32:]

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.source = Path(tmp.name).resolve() / 'source.blend'
        self.target = Path(tmp.name).resolve() / 'clean.blend'

    @staticmethod
    def block(directory, kind=854):
        body = b'Title'.ljust(96, b'\0') + directory.ljust(1282, b'\0') + b'File'.ljust(902, b'\0')
        return struct.pack('<4sIQQQ', b'DATA', kind, 42, len(body), 1) + body

    def test_changes_only_the_directory_including_stale_tail(self):
        retained = self.block(b'//assets/')
        dirty = self.block(b'/var/folders/example/\0trailing history') + retained
        dirty += self.block(b'//\0/private/tmp/job/')
        clean = self.block(b'//') + retained + self.block(b'//')
        before = self.header + dirty + self.trailer
        expected = self.header + clean + self.trailer
        for compressed in (False, True):
            output = self.target.with_suffix(f'.{compressed}.blend')
            raw = zstd.compress(before) if compressed else before
            self.source.write_bytes(raw)
            self.assertEqual(portable.clean(self.source, output), 2)
            self.assertEqual(raw, self.source.read_bytes())
            result = output.read_bytes()
            self.assertEqual(zstd.decompress(result) if compressed else result, expected)
            again = output.with_suffix('.again.blend')
            self.assertEqual(portable.clean(output, again), 0)
            self.assertEqual(result, again.read_bytes())

    def test_refuses_unrelated_paths_and_invalid_layouts_before_writing(self):
        for block in [self.block(b'/Users/example/', 0), self.block(b'/tmp/new/', 0),
                      self.block(b'/elsewhere/scene/', 0), self.block(rb'C:\Assets\scene', 0),
                      self.block(b'/home/example/').replace(b'DATA', b'TEST'),
                      self.block(b'/home/example/')[:-1]]:
            self.source.write_bytes(self.header + block + self.trailer)
            with self.assertRaises(ValueError):
                portable.clean(self.source, self.target)
            self.assertFalse(self.target.exists())
        self.source.write_bytes(self.header + self.block(b'/home/example/') +
                                self.trailer.replace(b'SDNANAME', b'INVALID!'))
        with self.assertRaisesRegex(ValueError, 'schema'):
            portable.clean(self.source, self.target)
        self.assertFalse(self.target.exists())

    def test_refuses_checkout_or_sealed_destination_before_writing(self):
        self.source.write_bytes(self.header + self.block(b'/home/example/') + self.trailer)
        for marker in ('.git', '.crossing-source.json'):
            base = self.target.parent / marker[1:]
            nested = base / 'Crossing'
            nested.mkdir(parents=True)
            (base / marker).touch()
            output = nested / self.target.name
            with self.assertRaisesRegex(ValueError, 'private path'):
                portable.clean(self.source, output)
            self.assertFalse(output.exists())

    def test_never_overwrites_existing_files_or_links(self):
        scene = self.header + self.block(b'/home/example/') + self.trailer
        self.source.write_bytes(scene)
        self.target.symlink_to(self.source)
        for output in (self.source, self.target):
            with self.assertRaises(FileExistsError):
                portable.clean(self.source, output)
        self.assertEqual(self.source.read_bytes(), scene)

    def test_prepares_only_file_browsers(self):
        writes = []

        class Params:
            directory = property(lambda self: b'/home/example/', lambda self, value: writes.append(value))

        spaces = [SimpleNamespace(type=kind, params=Params()) for kind in ('VIEW_3D', 'FILE_BROWSER')]
        spaces.append(SimpleNamespace(type='FILE_BROWSER', params=None))
        screens = [SimpleNamespace(areas=[SimpleNamespace(spaces=spaces)])]
        portable.prepare(SimpleNamespace(data=SimpleNamespace(screens=screens)))
        self.assertEqual(writes, [b'/' * 1281, b'//'])


if __name__ == '__main__':
    unittest.main()
