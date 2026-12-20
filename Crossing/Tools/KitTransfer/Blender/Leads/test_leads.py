"""Fast game payload checks. The two real Blender reopens use leads.py --exercise."""
from dataclasses import replace
from pathlib import Path
from struct import pack
import unittest

from leads import clean_master, RESOURCES
from rfm import changes, decode

HERE = Path(__file__).resolve().parent


class LeadTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.april = (RESOURCES / 'April.bytes').read_bytes()
        cls.lintel = (RESOURCES / 'Lintel.bytes').read_bytes()

    def test_current_leads(self):
        for name, data, parts, meshes, frames, fans in (
                ('April', self.april, 26, 21, 1, 0), ('Lintel', self.lintel, 274, 32, 24, 4)):
            with self.subTest(name=name):
                clean_master(HERE / (name + '.blend'))
                rig = decode(data)
                self.assertEqual(rig.encode(), data)
                self.assertEqual(len(rig.materials), 7)
                self.assertEqual(len(rig.parts), parts)
                self.assertEqual(len(set(rig.links())), meshes)
                self.assertEqual(rig.frames, frames)
                self.assertEqual(sum(len(p.geometry.samples) == 7 for p in rig.parts), fans)

    def test_invalid_streams(self):
        for bad in (b'', b'RFM0' + self.april[4:], self.april[:-1], self.april + b'!',
                    self.april[:-4] + pack('<f', float('nan'))):
            with self.assertRaises(ValueError):
                decode(bad)

    def test_detect_broken_links_and_inventory(self):
        rig = decode(self.april)
        links = rig.links()
        with self.assertRaisesRegex(ValueError, 'instances'):
            changes(rig, rig, list(range(len(links))))
        with self.assertRaisesRegex(ValueError, 'inventory'):
            changes(rig, replace(rig, parts=rig.parts[:-1]), links)
        with self.assertRaisesRegex(ValueError, 'inventory'):
            changes(rig, replace(rig, materials=rig.materials[::-1]), links)
        with self.assertRaisesRegex(ValueError, 'Stride'):
            changes(rig, replace(rig, stride=.01), links)

    def test_distinguish_normal_and_topology(self):
        original = decode(self.lintel)
        candidate = decode(self.lintel)
        links = original.links()
        part = next(p for p in candidate.parts if len(p.geometry.samples) == 7)
        geo = part.geometry
        geo.samples = geo.samples.copy()
        geo.samples[3, 1, 3:] *= -1
        self.assertEqual(changes(original, candidate, links), ['normal[3]=' + part.name])
        slot, faces = geo.groups[0]
        geo.groups[0] = slot, faces[:, ::-1].copy()
        self.assertEqual(changes(original, candidate, links), ['normal[3]=' + part.name, 'topology=' + part.name])

    def test_detached_or_propagated_edit(self):
        original = decode(self.april)
        candidate = decode(self.april)
        links = original.links()
        owner = next(i for i in links if links.count(i) > 1)
        master = candidate.parts[owner]
        master.geometry.samples = master.geometry.samples.copy()
        master.geometry.samples[0, :, 0] += .0001
        with self.assertRaisesRegex(ValueError, 'instances'):
            changes(original, candidate, links)
        for i, link in enumerate(links):
            if link == owner:
                candidate.parts[i].geometry = master.geometry
        self.assertEqual(changes(original, candidate, links), ['position[0]=' + master.name])


if __name__ == '__main__':
    unittest.main()
