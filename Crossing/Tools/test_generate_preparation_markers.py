import unittest,tempfile,pathlib,copy
from generate_preparation_markers import generate,digest
class MarkerTests(unittest.TestCase):
    def setUp(self):
        self.scope=tempfile.TemporaryDirectory();self.addCleanup(self.scope.cleanup)
        self.root=pathlib.Path(self.scope.name)
        self.path="Crossing/Tests/Example.cs";p=self.root/self.path;p.parent.mkdir(parents=True)
        self.anchor="            Require(value>0, \"original assertion\");\n"
        self.source="    public static partial class DuelChecks\n    {\n        private static void Example()\n        {\n"+self.anchor+"            d.Step();\n        }\n    }\n"
        p.write_text(self.source);self.site="marker-example-0123456789ab"
        self.row={"site":self.site,"path":self.path,"qualification":"observation-only; prior assertions remain live","omitted":[],"anchor":self.anchor,"anchorSha256":digest(self.anchor),"sourceSha256":digest(self.source),"game":"d","outputs":[{"type":"int","name":"Value","expression":"value"}]}
    def test_marker_after_assertion(self):
        diff=generate(self.root,{"markers":[self.row]},[self.site]);self.assertIn("WantsPreparationMarker",diff);self.assertIn("new PreparationMarker0123456789ab(value)",diff);self.assertNotIn("-"+self.anchor,diff)
    def test_stale_source(self):
        (self.root/self.path).write_text(self.source+"\n")
        with self.assertRaises(ValueError):generate(self.root,{"markers":[self.row]},[self.site])
    def test_incomplete(self):
        self.row["omitted"]=["contact:complex"]
        with self.assertRaises(ValueError):generate(self.root,{"markers":[self.row]},[self.site])
    def test_duplicate(self):
        with self.assertRaises(ValueError):generate(self.root,{"markers":[self.row,self.row]},[self.site])
    def test_non_scalar(self):
        self.row["outputs"][0]["type"]="object"
        with self.assertRaises(ValueError):generate(self.root,{"markers":[self.row]},[self.site])
if __name__=="__main__":unittest.main()
