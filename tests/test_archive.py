"""Integration tests for the compiled Windows app. Only synthetic data is used."""
import hashlib
import io
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import unittest

EXE = Path(__file__).resolve().parents[1] / "build" / "TarStamp.exe"


def invoke(*args, exit_code=0):
    result = subprocess.run([str(EXE), *map(str, args)], capture_output=True, timeout=60)
    if result.returncode != exit_code:
        raise AssertionError((args, result.returncode, result.stderr[:400]))
    return result


class ArchiveTests(unittest.TestCase):
    def setUp(self):
        self.sandbox = tempfile.TemporaryDirectory(prefix="tarstamp_")
        self.addCleanup(self.sandbox.cleanup)
        self.base = Path(self.sandbox.name)
        self.src = self.base / "示例 & Folder 01"
        self.src.mkdir()

    def run_pack(self, *options):
        before = set(self.base.glob("*.tar"))
        invoke("pack", self.src, *options)
        added = set(self.base.glob("*.tar")) - before
        self.assertEqual(len(added), 1)
        dest = added.pop()
        self.assertRegex(dest.name, "^" + re.escape(self.src.name) + r"_\d{8}-\d{6}(-\d{2,})?\.tar$")
        self.assertFalse(list(self.base.glob("*.partial")))
        invoke("verify", dest)
        return dest

    def test_round_trip(self):
        nested = self.src / ("路径" * 22) / "nested test"
        nested.mkdir(parents=True)
        (nested / "空目录").mkdir()
        (nested / "file 中文.txt").write_bytes("示例文本\n".encode())
        (self.src / ".ignore").write_bytes(b"ignored-by-nothing")
        (self.src / "-test").write_bytes(b"-")
        for size in (0, 1, 511, 512, 513, 1048581, 2097152):
            (self.src / ("data%d" % size)).write_bytes(bytes(range(256)) * (size // 256) + bytes(range(size % 256)))
        tar_path = self.run_pack()
        original = {p.relative_to(self.base).as_posix(): p for p in (self.src, *self.src.rglob("*"))}
        with tarfile.open(tar_path, "r:") as archive:
            self.assertCountEqual(archive.getnames(), original)
            for entry in archive:
                p = original[entry.name]
                self.assertEqual(entry.isdir(), p.is_dir())
                self.assertAlmostEqual(entry.mtime, p.stat().st_mtime, delta=0.001)
                if entry.isfile():
                    self.assertEqual(archive.extractfile(entry).read(), p.read_bytes())
            stamp = archive.getmembers()[0].pax_headers["comment"].split("=")[1].encode("ascii")
            normalized = tar_path.read_bytes().replace(stamp, b"0" * 64, 1)
            self.assertEqual(hashlib.sha256(normalized).hexdigest().encode("ascii"), stamp)
        unpacked = self.base / "extracted"
        unpacked.mkdir()
        subprocess.run(["tar.exe", "-xf", str(tar_path), "-C", str(unpacked)], check=True, timeout=60)
        self.assertCountEqual([p.relative_to(unpacked).as_posix() for p in unpacked.rglob("*")], original)
        for rel, src in original.items():
            if src.is_file():
                self.assertEqual(src.read_bytes(), (unpacked / rel).read_bytes())

    def test_supplementary_unicode(self):
        # The Windows tar.exe console may reject names outside its code page.
        # Check UTF-8 PAX paths with an independent standard-library reader.
        nested = self.src / ("子目录" * 20) / ("深" * 90) / ("目录" * 38)
        nested.mkdir(parents=True)
        entry = nested / "🌲.txt"
        entry.write_bytes(b"unicode")
        dest = self.run_pack()
        with tarfile.open(dest, "r:") as archive:
            self.assertEqual(archive.extractfile(entry.relative_to(self.base).as_posix()).read(), b"unicode")

    def test_locked_file(self):
        import ctypes
        from ctypes import wintypes
        api = ctypes.WinDLL("kernel32", use_last_error=True)
        create = api.CreateFileW
        create.restype = wintypes.HANDLE
        create.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                           wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        target = self.src / "locked.bin"
        target.write_bytes(b"keep")
        handle = create(str(target), 0x80000000, 0, None, 3, 0, None)
        self.assertNotEqual(handle, wintypes.HANDLE(-1).value)
        try:
            invoke("pack", self.src, exit_code=1)
            self.assertFalse(list(self.base.glob("*.tar")))
            self.assertFalse(list(self.base.glob("*.partial")))
        finally:
            api.CloseHandle(wintypes.HANDLE(handle))
        self.assertEqual(target.read_bytes(), b"keep")

    def test_corruption(self):
        payload = b"exact payload for bit-flip test"
        (self.src / "test.bin").write_bytes(payload)
        dest = self.run_pack("--fast")
        raw = dest.read_bytes()
        shutil.rmtree(self.src)
        invoke("verify", dest)
        for pos in (0, raw.index(b"SHA256=") + 9, raw.index(payload), len(raw) - 1):
            changed = bytearray(raw)
            changed[pos] ^= 1
            dest.write_bytes(changed)
            invoke("verify", dest, exit_code=1)
        for changed in (raw[:-1], raw[:-512], raw + bytes(512), bytes(1024)):
            dest.write_bytes(changed)
            invoke("verify", dest, exit_code=1)

    def test_empty_directory_and_repeat(self):
        a = self.run_pack()
        original = a.read_bytes()
        b = self.run_pack("--fast")
        self.assertNotEqual(a, b)
        self.assertEqual(a.read_bytes(), original)
        self.assertEqual(list(self.src.iterdir()), [])

    def test_wrong_file_and_arguments(self):
        foreign = self.base / "ordinary.tar"
        with tarfile.open(foreign, "w") as archive:
            archive.addfile(tarfile.TarInfo("regular"), io.BytesIO())
        invoke("verify", foreign, exit_code=1)
        invoke("pack", self.base / "missing", exit_code=1)
        invoke("pack", self.src, "--unknown", exit_code=2)
        self.assertFalse(list(self.base.glob("*.partial")))


if __name__ == "__main__":
    unittest.main(verbosity=2)
