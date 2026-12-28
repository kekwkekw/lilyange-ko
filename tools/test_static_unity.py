import struct
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from crawler import static_unity as s, source_inventory as inv


class UnityReadTests(unittest.TestCase):
    def test_literals_without_non_japanese(self):
        msg="表示".encode()
        header=struct.pack("<6I",0xFAB11BAF,31,24,16,40,len(msg)+4)
        raw=header+struct.pack("<4I",4,0,len(msg),4)+b"test"+msg
        data=s.code_literals(raw)
        self.assertEqual(data["entries"],2)
        self.assertEqual(data["rows"],[dict(source_jp="表示",index=1,kind="literal")])
        with self.assertRaises(ValueError):s.code_literals(raw[:-1])
        with self.assertRaises(ValueError):s.code_literals(raw[:4]+struct.pack("<I",99)+raw[8:])
        with self.assertRaises(ValueError):s.code_literals(raw[:32]+struct.pack("<I",9999)+raw[36:])

    def test_nested_and_length_prefixed(self):
        self.assertEqual(list(s.values({"steps":[{"m_Text":"表示"}]})),[("steps[0].m_Text","表示")])
        raw=struct.pack("<I",6)+"表示".encode()
        self.assertEqual(list(s.aligned(raw)),[(0,"表示")])
        self.assertEqual(list(s.aligned(b"x"+raw)),[])

    def test_changed_bundle_never_reused(self):
        import json,hashlib
        with TemporaryDirectory() as tmp:
            root=Path(tmp)
            path=root/"raw.bundle";path.write_bytes(b"new")
            key=hashlib.sha256(b"old").hexdigest()
            record=dict(raw_path=str(path),raw_sha256=key,actual_bytes=3,group_guess="test",internal_id="sample")
            (root/"Android.json").write_text(json.dumps({"verified":[record]}))
            inv.dump(root/"cache",[dict(sha256=key,version=s.VERSION,state="scanned",scenario=False,rows=[],counts={})])
            self.assertEqual(s.scan_platform(root,"Android",root/"out",root/"cache")["failed"],1)
            self.assertEqual(next(inv.lines(root/"out"))["state"],"failed")
