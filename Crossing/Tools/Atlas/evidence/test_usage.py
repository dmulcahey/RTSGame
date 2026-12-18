import json
from pathlib import Path
import tempfile
import unittest
from uuid import uuid4

import usage


def time(sec):
    return f"2026-12-18T22:00:{sec:02d}Z"


def event(sec,total,last):
    def counts(k):
        return dict(input_tokens=k,cached_input_tokens=k//2,output_tokens=k//10)
    info=dict(total_token_usage=counts(total),last_token_usage=counts(last))
    return dict(timestamp=time(sec),type="event_msg",payload=dict(type="token_count",info=info))


class Usage(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.mapping=self.root/"mapping.json"
        self.id=str(uuid4())
        self.mapping.write_text(json.dumps(dict(root=self.id,day="2026/12/18",since=time(2),until=time(5),
            stages=[[time(0),"early"],[time(4),"late"]],workers={"root":["coordination","shared"]},
            accepted={"visual":[dict(asset="CU-N14",at=time(3),evidence="ok.md")],"production":[]})))
        (self.root/"ok.md").write_text("pass")

    def session(self,uid,parent,rows,worker=None):
        payload=dict(id=uid,timestamp=time(0),parent_thread_id=parent,agent_path=worker,
                     source={"subagent":{"thread_spawn":{"parent_thread_id":parent}}} if worker else "cli")
        records=[dict(timestamp=time(0),type="session_meta",payload=payload),dict(type="response_item",payload="secret")]+rows
        (self.root/(uid+".jsonl")).write_text("".join(json.dumps(r)+"\n" for r in records))

    def test_tree_and_interval(self):
        self.session(self.id,None,[event(1,40,40),event(2,80,40),event(3,80,40),event(5,100,20)])
        child=str(uuid4())
        self.session(child,self.id,[event(3,100000,100000)],"/root/child")
        self.session(str(uuid4()),child,[event(4,100010,100010)],"/root/child/nested")
        self.session(str(uuid4()),self.id,[event(3,300000,300000)])
        self.session(str(uuid4()),str(uuid4()),[event(3,400000,400000)],"/root/unrelated")
        r=usage.report(self.mapping,directory=self.root)
        self.assertEqual(r["quality"],{"sessions":3,"duplicate_snapshots":1})
        self.assertEqual(r["total"]["input"],200050)
        self.assertEqual(r["total"]["over_100k_inputs"],1)
        self.assertEqual(r["total"]["repeated_input_proxy"],40)
        self.assertEqual(r["worker"]["root"]["generated_output"],4)
        self.assertEqual(r["stage"]["late"]["uncached_input"],50005)
        self.assertEqual(r["category"]["unknown"]["input"],200010)
        self.assertEqual(r["accepted"]["visual"]["count"],1)
        self.assertIsNone(r["accepted"]["production"]["portfolio_tokens_per_acceptance"])
        self.assertNotIn("secret",json.dumps(r))

    def test_reset_rejected(self):
        self.session(self.id,None,[event(2,100,100),event(3,50,50)])
        with self.assertRaises(ValueError):
            usage.report(self.mapping,directory=self.root)
