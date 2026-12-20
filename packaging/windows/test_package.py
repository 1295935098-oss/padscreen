"""Exercise the real release archive and reject corrupt/unsafe payloads."""
import hashlib
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

import package_setup as setup

PACKAGE = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else None


class ReleasePackage(unittest.TestCase):
    def test_archive_is_verified_before_unpacking(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            invalid = folder / "wrong.zip"
            with zipfile.ZipFile(invalid, "w") as package:
                package.writestr("PadScreen/Windows-x64/PadScreen.exe", b"wrong build")
            with self.assertRaises(ValueError):
                setup.prepare(invalid, folder / "out")
            self.assertFalse((folder / "out").exists())

    def test_unsafe_names(self):
        for name in ("../evil.dll", "a/../b", "C:/file", "sub\u005c\u005cfile", "bin:$DATA",
                     "folder/CON", "file\u0024nsis", "/abs", "usb/trailing. ", "bin/a*b", "a//b"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                setup.validate_name(name)

    def test_every_release_byte(self):
        with tempfile.TemporaryDirectory() as temp, zipfile.ZipFile(PACKAGE) as z:
            dest = Path(temp) / "input"
            names = setup.prepare(PACKAGE, dest)
            self.assertEqual(len(names), 35)
            self.assertEqual(len(set(n.lower() for n in names)), 35)
            for name in names:
                member = ("PadScreen/00-先读我.txt" if name == "Readme.txt" else
                          "PadScreen/Windows-x64/" + name)
                self.assertEqual((dest / name).read_bytes(), z.read(member))
            self.assertEqual(hashlib.sha256((dest / "PadScreen.exe").read_bytes()).hexdigest(),
                             "8ec07c6e8a22d7a8c0ff532cdf3d7fc74548ebeb92d7d3dd63360eb44372a95f")
            self.assertIn("vdd/ParsecVDisplay-setup.exe", names)
            self.assertNotIn("usb/adb.exe", names)
            self.assertIn("licenses/USB-sources/libplist-source.zip", names)


if __name__ == "__main__":
    if not PACKAGE:
        raise SystemExit("Pass the official Windows ZIP path")
    unittest.main(argv=[sys.argv[0]], verbosity=2)
