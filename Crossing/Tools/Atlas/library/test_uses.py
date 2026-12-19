"""Consumer controls. Deliberately omit a runtime attachment and force broad verification."""
import unittest
from pathlib import Path
import tempfile

import uses as u


class Uses(unittest.TestCase):
    def test_transitive_and_cycle(self):
        graph = {'texture':{'material'},'material':{'kit'},'kit':{'assembly'},'assembly':{'kit'}}
        self.assertEqual(u.dependent(graph,'texture'),set(graph))

    def test_material_runtime_omission_and_stale_submission(self):
        prediction = dict(source='RidgeGlass.mat',consumers={'PublicLiftGlass':
                          dict(native={'PublicLiftGlass_LOD0.asset':'pinned'})},unknown=[])
        rows = [dict(frame=4,name='slot',parts=[dict(path='Moving/PublicLiftGlass',tier=0,draw=4,
                     materials=['RidgeGlass'],mesh='PublicLiftGlass_LOD0')])]
        self.assertFalse(u.compare(prediction,rows)['misses'])
        prediction['consumers'].clear()
        result = u.compare(prediction,rows)
        self.assertEqual(result['verification'],'full assembly')
        self.assertEqual(result['misses'][0]['path'],'Moving/PublicLiftGlass')
        rows[0]['frame'] = 5
        with self.assertRaises(ValueError):
            u.compare(prediction,rows)

    def test_material_and_indirect_prefab(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            assets = root/'Crossing/Assets'
            assets.mkdir(parents=True)
            for i,name in enumerate(('glass.mat','pane.prefab','kiosk.prefab')):
                (assets/(name+'.meta')).write_text(f'guid: {i+1:032x}')
                (assets/name).write_text(f'guid: {i:032x}')
            graph,_ = u.references(root)
            self.assertIn('Crossing/Assets/kiosk.prefab',u.dependent(graph,'Crossing/Assets/glass.mat'))
            (assets/'pane.prefab.meta').write_text('guid: '+f'{1:032x}')
            with self.assertRaisesRegex(ValueError,'duplicate GUID'):
                u.references(root)


if __name__=='__main__':
    unittest.main()
