import hashlib, unittest
from pathlib import Path
import sys
sys.dont_write_bytecode=True
from scan_preparation_candidates import mask_source,close,digest
from generate_semantic_adapters import instrument,parse

class Tests(unittest.TestCase):
    def setUp(self):
        self.sig="internal int FleetActor(int seat,Hull kind,(int X,int Y) p,int hp=0,bool loaded=false)"
        self.body="\n        {\n            using var edit = new Scenario.Edit(this);\n            return actor.Id;\n        }"
    def row(self,src):
        return {"helper":"FleetActor","signature":self.sig,"sourceSha256":digest(src),"methodAnchorSha256":digest(src.strip())}
    def test_exact_body(self):
        src="        "+self.sig+self.body
        changed, op=instrument(src,self.row(src),mask_source,close,digest)
        self.assertTrue(changed.endswith(self.body))
        self.assertIn("return id;",changed)
        self.assertIn("p.X, p.Y, hp, loaded, id",changed)
        self.assertEqual(op.replay,("op.Seat","op.Kind","(op.X, op.Y)","op.Hp","op.Loaded"))
    def test_bad_signature(self):
        for s in ("internal int FleetActor(int seat,Hull kind,ref int x)","internal int FleetActor(int seat,Hull kind,int actorId,int actorId)","internal int FleetActor(int seat,Hull kind,int x,)","internal void FleetActor(int seat,Hull kind)"):
            with self.subTest(s=s),self.assertRaises(ValueError):parse(s)
    def test_stale_source(self):
        src="        "+self.sig+self.body
        with self.assertRaises(ValueError):instrument(src+" ",self.row(src),mask_source,close,digest)
    def test_duplicate(self):
        src="        "+self.sig+self.body
        both=src+"\n"+src
        with self.assertRaises(ValueError):instrument(both,self.row(both),mask_source,close,digest)
    def test_invalid_bodies(self):
        for line in ("Step();","var nested=new Scenario.Edit(this);","FleetActor(seat,kind,p);","return 1;"):
            src="        "+self.sig+self.body.replace("return actor.Id;",line+"\n            return actor.Id;")
            with self.subTest(line=line),self.assertRaises(ValueError):instrument(src,self.row(src),mask_source,close,digest)
if __name__=="__main__":unittest.main()
