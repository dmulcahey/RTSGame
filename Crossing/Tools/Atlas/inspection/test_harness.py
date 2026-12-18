import json
import tempfile
import unittest
from pathlib import Path
from harness import compose, FILES, DRIVER, OVERLAYS, HERE

class Harness(unittest.TestCase):
    def setUp(self):
        d=tempfile.TemporaryDirectory(dir='/private/tmp')
        self.addCleanup(d.cleanup)
        self.p=Path(d.name)/'Crossing'
        self.archive=self.p.parent/'receipt'
        self.source=self.p/'Assets'
        for name in FILES:
            f=self.source/name
            f.parent.mkdir(exist_ok=True,parents=True)
            if name!=DRIVER:
                f.write_bytes((HERE.parents[2]/'Assets'/name).read_bytes())
        (self.source/DRIVER).write_text('''
            Save("menu");
            foreach(var c in cameras)if(c.enabled&&c.targetTexture!=null)
                File.WriteAllBytes(root+"/"+label+".jpg",image.EncodeToJPG(95));
if(photo.Item1=="plate"){
var originalMap=Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse");
''')

    def test_restore_exact_and_refuse_changed(self):
        before=[(self.source/n).read_bytes() for n in FILES]
        compose(self.p,self.archive,False)
        added=self.source/OVERLAYS[0]
        original=added.read_bytes()
        added.write_bytes(b'changed')
        with self.assertRaises(ValueError):
            compose(self.p,self.archive,False,True)
        self.assertEqual(added.read_bytes(),b'changed')
        added.write_bytes(original)
        compose(self.p,self.archive,False,True)
        self.assertEqual(before,[(self.source/n).read_bytes() for n in FILES])
        self.assertTrue(all(not (self.source/n).exists() for n in OVERLAYS))

    def test_scope(self):
        with self.assertRaises(ValueError):
            compose(HERE.parents[2],self.archive,False)
        with self.assertRaises(ValueError):
            compose(self.p,self.source/'archive',False)

    def test_instanced_context(self):
        from assembly_check import check_controls
        from PIL import Image
        control=dict(labels=['play'],baseline='base.png',size=[8,8],
                     regions={'support':[0,4,8,8]},max_rgb_mae=10)
        image=Image.new('RGB',(8,8),'white')
        image.save(self.p/'base.png')
        image.save(self.p/'play.png')
        image.paste('black',(0,4,8,8))
        image.save(self.p/'play-absent.png')
        issues=[]
        check_controls(self.p,[control],{'play':None},issues)
        self.assertEqual([x[:2] for x in issues],[['play-absent.png','support']])

    def test_clipped_mount(self):
        from assembly_check import centered
        camera=[0,4.5924,-5.283,.350207,0,0,.936672,23]
        mount=[-2.54,.795,-.334,-1.846,1.177,.324]
        self.assertFalse(centered(camera,[3.072,4.915,0,0],mount))
        self.assertTrue(centered(camera,[1.765,2.824,0,0],mount))

    def test_kit_coverage(self):
        cases=json.loads((HERE/'assemblies.json').read_text())['cases']
        self.assertEqual(len(cases),32)
        self.assertEqual(len({(c['asset'],c['name']) for c in cases}),32)
        for c in cases:
            self.assertTrue((HERE.parents[2]/'Assets/Valley/Resources/Valley/Kits'/(c['kit']+'.prefab')).is_file())
            self.assertIn(c['forced'],(-1,0,1,2))

if __name__=='__main__':unittest.main()
