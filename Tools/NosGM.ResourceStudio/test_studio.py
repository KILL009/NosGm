import json
import shutil
import subprocess
import tempfile
import threading
import unittest
import urllib.request
from pathlib import Path
from urllib.error import HTTPError

from studio import Handler, HTTPServer, Project


class Synthetic(Project):
    """Stand-in for CLI calls. Test the workspace, not the actual codecs."""
    fail = corrupt = False

    def run(self, group, op, src, flag, out, *opts):
        assert flag == "--out"
        if group == "archive":
            if op == "unpack":
                out.mkdir()
                (out / "42.bin").write_bytes(b"bad" if self.corrupt else src.read_bytes())
            else:
                out.write_bytes((src / "42.bin").read_bytes())
        elif op == "pack" and self.fail:
            raise ValueError("codec")
        else:
            shutil.copyfile(src, out)


class TestStudio(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.source = self.root / "NSmcData.NOS"
        self.source.write_bytes(b'{"frame":0}')
        self.work = self.root / "work"
        self.work.mkdir()
        self.p = Synthetic(self.work, self.source, None)
        self.assertEqual(self.p.decode("0"), [["asset.json", True]])

    def test_save_build_restore(self):
        p = self.p
        p.save("0", 0, b'{"frame":1}')
        p.save("0", 0, b'{"frame":2}')
        self.assertNotEqual(p.build(), p.sha)
        self.assertEqual(p.result.read_bytes(), b'{"frame":2}')
        self.assertEqual(p.undo(), "0")
        self.assertIsNone(p.result)
        self.assertEqual(p.entries["0"].read_bytes(), b'{"frame":1}')
        p.undo()
        self.assertEqual(p.build(), p.sha)
        self.assertEqual(self.source.read_bytes(), b'{"frame":0}')
        self.assertEqual(p.original.read_bytes(), self.source.read_bytes())

    def test_rollback(self):
        p = self.p
        with self.assertRaises(ValueError):
            p.save("0", 0, b'{')
        p.fail = True
        with self.assertRaisesRegex(ValueError, "codec"):
            p.save("0", 0, b'{}')
        self.assertEqual(p.views["0"][0].read_bytes(), self.source.read_bytes())
        self.assertEqual(p.entries["0"].read_bytes(), self.source.read_bytes())
        self.assertFalse(p.history)

    def test_corruption(self):
        self.p.corrupt = True
        with self.assertRaisesRegex(ValueError, "coincide"):
            self.p.build()
        self.assertIsNone(self.p.result)

    def test_grid_read_only(self):
        grid = self.root / "NStcData.NOS"
        grid.write_bytes(b"grid")
        folder = self.root / "grid"
        folder.mkdir()
        p = Synthetic(folder, grid, None)
        self.assertEqual(p.decode("0"), [["grid.png", False]])
        with self.assertRaises(ValueError):
            p.save("0", 0, b"invalid")

    def test_http(self):
        with HTTPServer(("127.0.0.1", 0), Handler) as server:
            server.project = self.p
            server.prefix = "/session/"
            server.host = "127.0.0.1:" + str(server.server_port)
            origin = "http://" + server.host
            url = origin + server.prefix
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            def get(path, data=None, headers=None):
                req = urllib.request.Request(path, data=data, headers=headers or {})
                with urllib.request.urlopen(req, timeout=3) as response:
                    return response.read()
            try:
                self.assertIn(b"ResourceStudio", get(url))
                self.assertEqual(json.loads(get(url + "info"))["group"], "animation")
                for path in [origin + "/info", url + "raw?k=../", url + "result"]:
                    with self.assertRaises(HTTPError):
                        get(path)
                with self.assertRaises(HTTPError):
                    get(url + "save?k=0", b"{}", {"Origin": "https://example.org"})
                get(url + "save?k=0", b"{}", {"Origin": origin})
                get(url + "build", b"", {"Origin": origin})
                self.assertEqual(get(url + "result"), b"{}")
                self.assertEqual(get(url + "original"), self.source.read_bytes())
            finally:
                server.shutdown()
                thread.join()

    @unittest.skipUnless(shutil.which("taletool"), "Requires external taletool")
    def test_real_archive(self):
        tool = Path(shutil.which("taletool")).resolve()
        raw = self.root / "input"
        raw.mkdir()
        (raw / "1.bin").write_bytes(bytes(range(64)))
        path = self.root / "NStcData.NOS"
        subprocess.run([tool, "archive", "pack", raw, "--out", path,
                        "--chunking", "single"], check=True)
        folder = self.root / "real"
        folder.mkdir()
        p = Project(folder, path, tool)
        self.assertIn(bytes(range(64)), [f.read_bytes() for f in p.entries.values()])
        p.build()
