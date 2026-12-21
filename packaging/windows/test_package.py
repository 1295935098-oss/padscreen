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
    def test_distinct_installer_identity(self):
        self.assertEqual(setup.OUT, "PadScreen-1.0.16-beta1-Setup-x64.exe")

    def test_folder_guards_cover_every_payload_directory(self):
        with tempfile.TemporaryDirectory() as temp:
            dest = Path(temp)
            names = setup.prepare(PACKAGE, dest / "input")
            setup.emit_manifest(names, dest)
            manifest = (dest / "payload.nsh").read_text(encoding="utf-8-sig")
            self.assertIn("!macro CheckDirectories", manifest)
            guard = manifest.split("!macro CheckDirectories", 1)[1].split("!macroend", 1)[0]
            dirs = {str(d) for n in names for d in Path(n).parents if str(d) != "."}
            self.assertTrue(dirs)
            for folder in dirs:
                self.assertIn(folder + '"', guard)
            self.assertLessEqual(max(len(n) for n in names) + 170 + len(r"\.setup-restore\\") + 1, 248)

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
            self.assertEqual(len(names), 36)
            self.assertEqual(len(set(n.lower() for n in names)), 36)
            for name in names:
                member = ("PadScreen/00-先读我.txt" if name == "Readme.txt" else
                          "PadScreen/Windows-x64/" + name)
                self.assertEqual((dest / name).read_bytes(), z.read(member))
            self.assertEqual(hashlib.sha256((dest / "PadScreen.exe").read_bytes()).hexdigest(),
                             "971e09e7a00b17ac2863d220694e46103a2116be5bd60d153db8f5dbbc418674")
            self.assertIn("vdd/ParsecVDisplay-setup.exe", names)
            self.assertNotIn("usb/adb.exe", names)
            self.assertIn("licenses/USB-sources/libplist-source.zip", names)


if __name__ == "__main__":
    if not PACKAGE:
        raise SystemExit("Pass the official Windows ZIP path")
    unittest.main(argv=[sys.argv[0]], verbosity=2)
