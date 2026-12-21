"""Build one Windows installer from the verified v1.0.16 archive."""
import argparse
import hashlib
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import tempfile
import zipfile

VERSION = "1.0.16"
WINDOWS_SHA256 = "061d27ea93edb24def5ed841fcf7ed279c9f9a1e429aac9899f9de52aa772cf4"
NSIS_SHA256 = "ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8"
COMPILER_SHA256 = "4ec390d0f96f9728507fbc2f4e91311dd90bfc6c8ddfe2159357b3651ae151c0"
OUT = f"PadScreen-{VERSION}-beta1-Setup-x64.exe"
HERE = Path(__file__).resolve().parent


def sha256(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for data in iter(lambda: f.read(1024 * 1024), b""):
            h.update(data)
    return h.hexdigest()


def validate_name(name):
    # Only ordinary relative file names. No NSIS variables or wildcard expansion.
    for part in name.split("/"):
        if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", part)
                or part.endswith(".")
                or re.fullmatch(r"(?:aux|con|prn|nul|com[0-9]|lpt[0-9])", part.split(".")[0], re.I)):
            raise ValueError(f"Unsafe payload name: {name!r}")


def prepare(archive, dest):
    if sha256(archive) != WINDOWS_SHA256:
        raise ValueError("Windows archive does not match the published SHA-256")
    names = {}
    prefix = "PadScreen/Windows-x64/"
    with zipfile.ZipFile(archive) as z:
        for item in z.infolist():
            if item.filename == "PadScreen/00-先读我.txt":
                name = "Readme.txt"
            elif item.filename.startswith(prefix):
                name = item.filename[len(prefix):]
            else:
                raise ValueError(f"Unexpected entry {item.filename}")
            validate_name(name)
            if name.casefold() in {k.casefold() for k in names} or not item.file_size:
                raise ValueError(f"Duplicate or empty entry {name}")
            names[name] = item
        if len(names) != 36 or not {"PadScreen.exe", "padscreen.ico", "usb/iproxy.exe",
                                    "Readme.txt", "vdd/ParsecVDisplay-setup.exe"}.issubset(names):
            raise ValueError("Unexpected release layout")
        dest.mkdir()
        for name, item in names.items():
            target = dest / name
            target.parent.mkdir(parents=True, exist_ok=True)
            with z.open(item) as src, target.open("xb") as out:
                shutil.copyfileobj(src, out)
    return sorted(names)


def emit_manifest(names, folder):
    def winpath(name):
        return name.replace("/", "\\")
    dirs = sorted({str(p) for name in names for p in PurePosixPath(name).parents if str(p) != "."})
    blocks = [f'!define VERSION "{VERSION}"', f'!define OUTPUT "{OUT}"', '!macro Payload ACTION']
    for name in names + ["Uninstall.exe"]:
        blocks.append(f'  !insertmacro ${{ACTION}} "{winpath(name)}"')
    blocks += ['!macroend', '!macro Layout ROOT']
    for sub in dirs:
        blocks.append(f'  CreateDirectory "${{ROOT}}\\{winpath(sub)}"')
    blocks += ['!macroend', '!macro CheckDirectories ROOT FAIL']
    for sub in dirs:
        blocks.append(f'  !insertmacro CheckPlainPath "${{ROOT}}\\{winpath(sub)}" ${{FAIL}}')
    blocks += ['!macroend', '!macro CleanEmptyFolders ROOT']
    for sub in reversed(dirs):
        blocks.append(f'  RMDir "${{ROOT}}\\{winpath(sub)}"')
    blocks += ['  RMDir "${ROOT}"', '!macroend', '!macro ExtractPayload']
    total = 0
    for name in names:
        size = (folder / "input" / name).stat().st_size
        total += (size + 1023) // 1024
        parent = winpath(str(PurePosixPath(name).parent))
        outdir = "$Stage" if parent == "." else "$Stage\\" + parent
        blocks += [f'  SetOutPath "{outdir}"', f'  File "input\\{winpath(name)}"',
                   f'  !insertmacro CheckFile "{winpath(name)}" {size}']
    blocks += ['!macroend', f'!define SIZE_KIB {total}', '']
    (folder / "payload.nsh").write_text("\n".join(blocks), encoding="utf-8-sig")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zip", required=True, type=Path)
    parser.add_argument("--nsis", required=True, type=Path, help="Official nsis-3.13.zip")
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    if sha256(args.nsis) != NSIS_SHA256:
        raise ValueError("Wrong NSIS distribution")
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent, prefix="setup-") as tmp:
        stage = Path(tmp)
        names = prepare(args.zip, stage / "input")
        emit_manifest(names, stage)
        shutil.copyfile(HERE / "PadScreen.nsi", stage / "PadScreen.nsi")
        with zipfile.ZipFile(args.nsis) as z:
            z.extractall(stage)
        compiler = stage / "nsis-3.13" / "makensis.exe"
        if sha256(compiler) != COMPILER_SHA256:
            raise ValueError("Unexpected NSIS compiler")
        subprocess.run([str(compiler), "/V3", "/WX", "/INPUTCHARSET", "UTF8",
                        "PadScreen.nsi"], cwd=stage, check=True)
        exe = stage / OUT
        with exe.open("rb") as stream:
            header = stream.read(2)
        if exe.stat().st_size < 40_000_000 or header != b"MZ":
            raise ValueError("Invalid installer")
        result = out / OUT
        exe.replace(result)
        digest = sha256(result)
        (out / (OUT + ".sha256")).write_bytes(f"{digest}  {OUT}\n".encode("ascii"))
        print(f"Verified {len(names)} inputs.  {digest}  {OUT}")


if __name__ == "__main__":
    main()
