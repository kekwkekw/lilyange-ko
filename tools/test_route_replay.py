import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from crawler import route_replay


class Replay(unittest.TestCase):
    def test_mismatch_and_old_snapshot(self):
        with TemporaryDirectory() as folder:
            p=Path(folder)
            src=p/"unbound.jsonl"
            audit={"summary":{"unbound_pairs":2}}
            self.assertIsNone(route_replay.export(audit,src,p))
            audit["replay"]=dict(total=2,states={"match":1,"owner_required":1},observed=1)
            r=dict(endpoint="/shop_index",path="a",source_sha256="f"*64,observed=True,
                   api="match",generic="different",scoped="match",state="owner_required",
                   simulated_endpoint="/shop_index",owner="/shop_index",context=True)
            src.write_text(json.dumps(r)+"\n"+json.dumps(dict(r,path="b",observed=False,state="match")))
            result=route_replay.export(audit,src,p)
            self.assertEqual(result["review_pairs"],1)
            self.assertEqual(result["observed_review_pairs"],1)
            self.assertEqual(len((p/"route_replay.csv").read_text(encoding="utf8").splitlines()),2)
            src.write_text((json.dumps(r)+"\n")*2)
            with self.assertRaises(ValueError):
                route_replay.export(audit,src,p)
