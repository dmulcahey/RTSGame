"""Offline tests with no project art or engine required."""
import hashlib
import json
import tempfile
import unittest
from pathlib import Path

import components as c


class Library(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.index=self.root/'example.json'
        row=dict.fromkeys(c.FIELDS,'example')
        row.update(kit='Spool', asset='AA-001', family='Mechanical bearing', views=['close'],
                   editable='master',dependencies=['master','paint.shader'], native='counters', decision='Pass for static example',
                   preview=['preview.png'], sockets=['Axis'], prefab='spool.prefab')
        files={'example':row['decision'], 'counters':'view,triangles\nclose,120\n',
               'master':'geometry','paint.shader':'original', 'preview.png':'preview', 'spool.prefab.meta':'guid: '+'f'*32,
               'spool.prefab':'  m_Name: Axis\n'}
        for i in range(3):
            path=c.KITS+f'Spool_LOD{i}.asset'
            guid=str(i+1)*32
            files[path]='--- !u!43 &4300000\n    indexCount: 12\n      m_Extent: {x: 1, y: 0.5, z: 2}\n    m_Extent: {x: 99, y: 99, z: 99}\n'
            files[path+'.meta']='guid: '+guid
            files['spool.prefab']+='  m_Mesh: {fileID: 4300000, guid: '+guid+', type: 2}\n'
        for name,content in files.items():
            p=self.root/name
            p.parent.mkdir(parents=True,exist_ok=True)
            p.write_text(content)
        pins={name:hashlib.sha256(value.encode()).hexdigest() for name,value in files.items()}
        pins['@Spool']=hashlib.sha256(json.dumps(row,sort_keys=True).encode()).hexdigest()
        self.index.write_text(json.dumps([row]))
        self.index.with_suffix('.sha256.json').write_text(json.dumps(pins))

    def find(self,q='',asset=None):
        return c.search(q,asset,root=self.root,index=self.index)

    def observe(self):
        return c.search(root=self.root,index=self.index,discover=True)

    def test_mixed_inventory_does_not_inherit_decisions(self):
        rows=json.loads(self.index.read_text())
        rows.append(dict(rows[0],kit='Other',editable='absent'))
        self.index.write_text(json.dumps(rows))
        good,bad=self.observe()
        self.assertEqual((good['status'],bad['status']),('matches record','unverified'))
        self.assertEqual(good['assembly'],'unverified')
        self.assertNotIn('decision',good)
        self.assertEqual(good['matching_native'],3)
        self.assertEqual((bad['levels'],bad['source']),([], 'unknown'))
        with self.assertRaises(ValueError):
            self.find()

    def test_same_mesh_changed_master_and_shader(self):
        for name in ('master','paint.shader'):
            (self.root/name).write_text('changed')
        row,=self.observe()
        self.assertEqual(row['matching_native'],3)
        self.assertEqual(row['source'],'changed')
        self.assertCountEqual(row['changed_inputs'],['master','paint.shader'])
        with self.assertRaises(ValueError):
            self.find()

    def test_missing_tier_and_prefab(self):
        (self.root/c.KITS/'Spool_LOD1.asset').unlink()
        (self.root/'spool.prefab').unlink()
        row,=self.observe()
        self.assertEqual([l['level'] for l in row['levels']],[0,2])
        self.assertFalse(any(l['prefab_link'] for l in row['levels']))
        self.assertIn('spool.prefab',row['changed_inputs'])
        self.assertIn(c.KITS+'Spool_LOD1.asset',row['changed_inputs'])

    def test_duplicate_identity_and_missing_pin(self):
        meta=self.root/c.KITS/'Spool_LOD1.asset.meta'
        meta.write_text('guid: '+'1'*32)
        self.index.with_suffix('.sha256.json').unlink()
        row,=self.observe()
        self.assertEqual(row['changed_inputs']['master'],'missing digest')
        self.assertIn('duplicate GUID',row['changed_inputs'][c.KITS+'Spool_LOD0.asset.meta'])
        rows=json.loads(self.index.read_text())
        self.index.write_text(json.dumps(rows*2))
        self.assertTrue(all('duplicate kit' in r['changed_inputs']['@Spool'] for r in self.observe()))
        with self.assertRaises(ValueError):
            self.find()

    def test_selection_and_unpadded_dimensions(self):
        row,=self.find('bearing mechanical','aa-001')
        self.assertEqual(len(row['levels']),3)
        self.assertEqual(row['levels'][0]['local_rest_metres_xyz'],[2,1,4])
        self.assertEqual(self.find('wood'),[])
        self.assertEqual(self.find(asset='AA-002'),[])

    def test_changed_dependency(self):
        (self.root/'master').write_text('changed')
        with self.assertRaisesRegex(ValueError,'Stale'):
            self.find()

    def test_historical_triplet_does_not_cover_added_levels(self):
        (self.root/c.KITS/'Spool_LOD3.asset').write_text('additional level')
        with self.assertRaisesRegex(ValueError,'Historical review level inventory'):
            self.find()
        observed, = self.observe()
        self.assertEqual(observed['status'],'unverified')
        self.assertEqual(observed['matching_native'],3)

    def test_truncated_entry(self):
        self.index.write_text('[{}]')
        with self.assertRaises(ValueError):
            self.find()

    def test_missing_evidence(self):
        (self.root/'preview.png').unlink()
        with self.assertRaisesRegex(ValueError,'Missing'):
            self.find()

    def test_tampered_restrictions(self):
        row,=json.loads(self.index.read_text())
        row['restrictions']='anything'
        self.index.write_text(json.dumps([row]))
        with self.assertRaisesRegex(ValueError,'definition changed'):
            self.find()


if __name__=='__main__':
    unittest.main()
