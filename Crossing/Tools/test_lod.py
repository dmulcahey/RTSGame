"""Shared authoring and runtime level policies. No Unity or Blender launch."""
import unittest

import lod


def document(count=3):
    cut = list(reversed(range(count)))
    profile = dict(id='body', units='pixels', thresholds=cut, rise=[n*1.1 for n in cut],
                   fall=[n*.9 for n in cut], shadow=min(1,count-1), reflection=count-1,
                   motion=[min(i,2) for i in range(count)])
    return dict(version=1, maximum=8, profiles=[profile], kits=[dict(name='Frame', profile='body')])


class ScreenPolicy(unittest.TestCase):
    def test_one_through_eight(self):
        for count in range(1, 9):
            book = lod.Catalogue(document(count))
            self.assertEqual(book.keys('Frame'), tuple('Frame_LOD'+str(i) for i in range(count)))
            for level in range(count):
                self.assertEqual(book.select('Frame', count-level-1), level)
            self.assertEqual(book.select('Frame', 8, shadow=True), min(1,count-1))
            self.assertEqual(book.select('Frame', 8, reflection=True), count-1)
            self.assertEqual(book.select('Frame', 8, reflection=True, shadow=True), count-1)
        self.assertEqual(book.select('Frame', 7, 1), 1)
        self.assertEqual(book.select('Frame', 7, 0), 0)
        self.assertEqual(book.select('Frame', 7.8, 1), 0)
        self.assertEqual(book.select('Frame', 6.2, 0), 1)

    def test_cull_and_return(self):
        d = document(1)
        d['profiles'][0].update(units='relative', thresholds=[.1], rise=[.12], fall=[.08])
        book = lod.Catalogue(d)
        self.assertEqual([book.select('Frame', .1, prior) for prior in (None, 0, 1)], [0,0,1])
        self.assertEqual(book.select('Frame', .07, 0), 1)
        self.assertEqual(book.select('Frame', .12, 1), 0)
        for size, prior in ((float('nan'), 0),(-1, 0),(True, None),(.5, 2),(.5, False)):
            with self.assertRaises(ValueError):
                book.select('Frame', size, prior)

    def test_refuse_invalid_authority(self):
        for bad in (document(0), document(9), document() | dict(maximum=10), document() | dict(version=True)):
            with self.assertRaises(ValueError):
                lod.Catalogue(bad)
        for change in (dict(id=' '), dict(fall=[2,1.1,0]),dict(shadow=3),dict(reflection=-1),
                       dict(motion=[0,1]),dict(motion=[0,1,3]),dict(thresholds=[1,1,0]),
                       dict(units='distance'),dict(rise=[1e45,1,0]),dict(fall=[.5,1e-70,0]),
                       dict(thresholds=[1.00000001,1,0],fall=[.9,.8,0])):
            d = document()
            d['profiles'][0].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                lod.Catalogue(d)

    def test_published_inventory(self):
        book = lod.read()
        names = {s.stem for s in (lod.ROOT/'Crossing/Assets/Valley/Resources/Valley/Kits').glob('*_LOD*.asset')}
        self.assertEqual(names, {key for part in book.kits for key in book.keys(part)})
        for part in book.kits:
            profile = book.policy(part)
            for i, boundary in enumerate(profile['thresholds']):
                self.assertEqual(book.select(part, boundary), i)


if __name__ == '__main__':
    unittest.main()
