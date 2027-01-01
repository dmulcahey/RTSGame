import copy,json,tempfile,unittest
from pathlib import Path
from preparation_source import mask_source,close,digest
from generate_semantic_adapters import load,wrapper,runtime,capture_values,changes,verify_generated_wrapper

CATALOG=Path(__file__).with_name("preparation_operations.json")
OPS=load(CATALOG)

class Tests(unittest.TestCase):
    def setUp(self):
        self.sig="internal int FleetActor(int seat,Hull kind,(int X,int Y) p,int hp=0,bool loaded=false)"
        self.body="\n        {\n            using var edit = new Scenario.Edit(this);\n            return actor.Id;\n        }"
    def row(self,src):
        r=copy.deepcopy(next(r for r in OPS if r["helper"]=="FleetActor"))
        r["signature"]["anchorSha256"]=digest(src.strip())
        return r
    def test_exact_body(self):
        src="        "+self.sig+self.body
        changed=wrapper(src,self.row(src),mask_source,close)
        self.assertTrue(changed.endswith(self.body))
        self.assertIn("return __semanticResult;",changed)
        self.assertIn("p.X, p.Y, hp, loaded, __semanticResult",changed)
        self.assertEqual(len(OPS),len({r["helper"] for r in OPS}))
        self.assertEqual(runtime(OPS),(CATALOG.parents[1]/"Tests/ScenarioPreparationOperationCatalogue.g.cs").read_text())
    def test_generated_catalogue_current(self):
        self.assertEqual(changes(CATALOG.parents[2],CATALOG,OPS),{})
        # The catalogue may still be legal after a wire tag edit. The
        # runtime reader must change with it before this check passes.
        doc=json.loads(CATALOG.read_text())
        doc["operations"][0]["tag"]+="-altered"
        with tempfile.TemporaryDirectory() as temp:
            changed=Path(temp)/CATALOG.name
            changed.write_text(json.dumps(doc))
            stale=changes(CATALOG.parents[2],changed,load(changed))
            self.assertIn("Crossing/Tests/ScenarioPreparationOperationCatalogue.g.cs",stale)
    def test_bad_signature(self):
        base=json.loads(CATALOG.read_text())
        with tempfile.TemporaryDirectory() as temp:
            path=Path(temp)/"catalog.json"
            equivalent=json.dumps(base,sort_keys=True)
            path.write_text(equivalent,encoding="utf-8")
            self.assertEqual(load(path),OPS)
            for version in (True,1.0,"1",2):
                path.write_text(json.dumps(dict(base,schema=version)),encoding="utf-8")
                with self.assertRaisesRegex(ValueError,"Unknown catalogue schema"):
                    load(path)
            ambiguous=(equivalent.replace('"schema": 1','"schema": 2, "schema": 1',1),
                       equivalent.replace('"returnType":','"returnType": "object", "returnType":',1))
            for content in ambiguous:
                self.assertNotEqual(content,equivalent)
                path.write_text(content,encoding="utf-8")
                with self.assertRaisesRegex(ValueError,"Duplicate preparation JSON field"):
                    load(path)
        for kind in ("duplicate","field","parameter","result","codec","unknown"):
            with self.subTest(kind=kind),tempfile.TemporaryDirectory() as temp:
                data=copy.deepcopy(base); row=data["operations"][0]
                if kind=="duplicate":data["operations"].append(copy.deepcopy(row))
                elif kind=="field":row["fields"][0]["type"]="object"
                elif kind=="parameter":row["signature"]["parameters"][0]["type"]="long"
                elif kind=="result":row["returns"]["kind"]="object"
                elif kind=="codec":row["arguments"][0]={"codec":"opaque","field":row["fields"][0]["name"]}
                else:row["guards"][0]["rule"]="unknown"
                path=Path(temp)/"catalog.json";path.write_text(json.dumps(data))
                with self.assertRaises(ValueError):load(path)
    def test_stale_source(self):
        src="        "+self.sig+self.body
        with self.assertRaises(ValueError):wrapper(src.replace("actor.Id","other.Id"),self.row(src),mask_source,close)
        fixture = next(row for row in OPS if row["helper"] == "CapacityFixture")
        source = (CATALOG.parents[2] / fixture["signature"]["path"]).read_text()
        verify_generated_wrapper("// Unrelated file comment.\n" + source, fixture, mask_source, close)
        changed = source.replace("RidgeAdd(seat, role, (x, y))", "RidgeAdd(seat, role, (x, x))", 1)
        self.assertNotEqual(source, changed)
        with self.assertRaisesRegex(ValueError, "Changed compiler helper body: CapacityFixture"):
            verify_generated_wrapper(changed, fixture, mask_source, close)
    def test_duplicate(self):
        src="        "+self.sig+self.body;both=src+"\n"+src
        with self.assertRaises(ValueError):wrapper(both,self.row(both),mask_source,close)
    def test_invalid_bodies(self):
        for line in ("Step();","var nested=new Scenario.Edit(this);","FleetActor(seat,kind,p);","return 1;"):
            src="        "+self.sig+self.body.replace("return actor.Id;",line+"\n            return actor.Id;")
            with self.subTest(line=line),self.assertRaises(ValueError):wrapper(src,self.row(src),mask_source,close)
        ids=next(r for r in OPS if r["helper"]=="PlugDoors")
        self.assertIn("(int[])__semanticResult.Clone()",capture_values(ids))
        result=runtime(OPS)
        self.assertIn("game.PlugDoors(op.SiteId, op.GuardsOnly).SequenceEqual(op.ActorIds)",result)
        self.assertIn("game.WatchEdge(op.Seat) != (op.Hidden, op.Emitter, op.Eye, op.Guard)",result)
        self.assertIn("game.StageConvoy(op.Seat, op.Kind, null)",result)
        self.assertNotIn("object[]",result)
if __name__=="__main__":unittest.main()
