#!/usr/bin/env python3
"""Validate the PadScreen iOS project without macOS or Xcode.

Checks:
  - project.yml / workflow YAML parse and key settings
  - every Assets.xcassets/Contents.json parses
  - Info.plist parses and contains the required privacy/ATS/orientation keys
  - AppIcon-1024.png is a real 1024x1024 RGB PNG
  - every Swift file has balanced brackets (comments/strings stripped)
  - no .xcodeproj has been committed

Usage (from the repository root):
    python clients/ios/tools/validate_project.py
"""

from __future__ import annotations

import json
import plistlib
import re
import struct
import sys
from pathlib import Path

try:
    import yaml
except ImportError:  # pragma: no cover - dev-time dependency
    yaml = None

ROOT = Path(__file__).resolve().parents[3]
PAD = ROOT / "clients" / "ios" / "PadScreen"
ASSETS = PAD / "Assets.xcassets"
WORKFLOW = ROOT / ".github" / "workflows" / "build-ios.yml"

failures: list[str] = []
notes: list[str] = []


def check(condition: bool, message: str) -> None:
    if condition:
        print(f"  ok   {message}")
    else:
        print(f"  FAIL {message}")
        failures.append(message)


def load_yaml(path: Path):
    if yaml is None:
        failures.append("PyYAML 未安装（python -m pip install pyyaml）")
        return None
    try:
        return yaml.safe_load(path.read_text(encoding="utf-8"))
    except Exception as exc:  # noqa: BLE001
        failures.append(f"YAML 解析失败 {path}: {exc}")
        return None


def strip_swift(source: str) -> str:
    """Remove comments and string literals so bracket counting is reliable."""
    out: list[str] = []
    index = 0
    length = len(source)
    while index < length:
        char = source[index]

        if source.startswith("//", index):
            newline = source.find("\n", index)
            if newline < 0:
                break
            index = newline
            continue

        if source.startswith("/*", index):
            depth = 1
            index += 2
            while index < length and depth:
                if source.startswith("/*", index):
                    depth += 1
                    index += 2
                elif source.startswith("*/", index):
                    depth -= 1
                    index += 2
                else:
                    index += 1
            continue

        if source.startswith('"""', index):
            end = source.find('"""', index + 3)
            index = length if end < 0 else end + 3
            continue

        if char == '"':
            index += 1
            while index < length:
                if source[index] == "\\":
                    index += 2
                    continue
                if source[index] == '"':
                    index += 1
                    break
                index += 1
            continue

        out.append(char)
        index += 1

    return "".join(out)


def validate_yaml() -> None:
    print("\n[YAML]")
    project = load_yaml(ROOT / "clients" / "ios" / "project.yml")
    if project:
        target = (project.get("targets") or {}).get("PadScreen") or {}
        settings = (target.get("settings") or {}).get("base") or {}
        check(project.get("name") == "PadScreen", "project.yml name = PadScreen")
        check(
            settings.get("PRODUCT_BUNDLE_IDENTIFIER") == "com.padscreen.app",
            "bundle id = com.padscreen.app",
        )
        check(target.get("deploymentTarget") == "15.0", "deployment target = 15.0")
        check(
            str(settings.get("TARGETED_DEVICE_FAMILY")) == "1,2",
            "TARGETED_DEVICE_FAMILY = 1,2",
        )
        check(
            settings.get("INFOPLIST_FILE") == "PadScreen/Info.plist",
            "INFOPLIST_FILE path",
        )
        check("PadScreen" in (project.get("schemes") or {}), "scheme PadScreen exists")

    workflow = load_yaml(WORKFLOW)
    if workflow:
        check("jobs" in workflow and "build" in workflow["jobs"], "workflow has build job")
        steps = workflow["jobs"]["build"].get("steps") or []
        names = [step.get("name", "") for step in steps]
        check(any("Preflight" in name for name in names), "workflow has preflight step")
        text = WORKFLOW.read_text(encoding="utf-8")
        for needle in (
            "runs-on: macos-15",
            "xcodegen generate",
            "CODE_SIGNING_ALLOWED=NO",
            "actions/upload-artifact",
            "PadScreen-v13-unsigned.ipa",
            "workflow_dispatch",
            "contents: read",
        ):
            check(needle in text, f"workflow contains {needle!r}")


def validate_assets() -> None:
    print("\n[Assets]")
    json_files = sorted(ASSETS.rglob("Contents.json"))
    check(bool(json_files), "asset catalog has Contents.json files")
    for path in json_files:
        try:
            json.loads(path.read_text(encoding="utf-8"))
            check(True, f"JSON parses: {path.relative_to(ROOT)}")
        except Exception as exc:  # noqa: BLE001
            check(False, f"JSON invalid {path.relative_to(ROOT)}: {exc}")

    icon_json = ASSETS / "AppIcon.appiconset" / "Contents.json"
    icon_meta = json.loads(icon_json.read_text(encoding="utf-8"))
    image = (icon_meta.get("images") or [{}])[0]
    check(image.get("size") == "1024x1024", "AppIcon size = 1024x1024")
    check(image.get("idiom") == "universal", "AppIcon idiom = universal")
    check(image.get("platform") == "ios", "AppIcon platform = ios")

    icon = ASSETS / "AppIcon.appiconset" / "AppIcon-1024.png"
    if not icon.is_file():
        check(False, "AppIcon-1024.png exists")
        return
    data = icon.read_bytes()
    check(data[:8] == b"\x89PNG\r\n\x1a\n", "AppIcon is a PNG")
    width, height = struct.unpack(">II", data[16:24])
    color_type = data[25]
    check((width, height) == (1024, 1024), f"AppIcon is 1024x1024 (got {width}x{height})")
    check(color_type == 2, f"AppIcon is RGB without alpha (color type {color_type})")

    try:
        plist = plistlib.loads((PAD / "Info.plist").read_bytes())
        check("NSLocalNetworkUsageDescription" in plist, "Info.plist has local network usage")
        ats = plist.get("NSAppTransportSecurity") or {}
        check(ats.get("NSAllowsArbitraryLoads") is True, "ATS allows ws:// cleartext")
        check(ats.get("NSAllowsLocalNetworking") is True, "ATS allows local networking")
        check(plist.get("CFBundleDisplayName") == "PadScreen", "display name = PadScreen")
        check("UILaunchScreen" in plist, "UILaunchScreen present")
        orientations = plist.get("UISupportedInterfaceOrientations~ipad") or []
        check("UIInterfaceOrientationLandscapeLeft" in orientations, "iPad landscape supported")
        check(plist.get("UIRequiresFullScreen") is True, "UIRequiresFullScreen = true")
    except Exception as exc:  # noqa: BLE001
        check(False, f"Info.plist invalid: {exc}")


def validate_swift() -> None:
    print("\n[Swift]")
    swift_files = sorted(PAD.glob("*.swift"))
    expected = {
        "PadScreenApp.swift",
        "ConnectView.swift",
        "StreamView.swift",
        "StreamClient.swift",
        "TouchSurface.swift",
        "Theme.swift",
        "USBStreamServer.swift",
        "SettingsView.swift",
    }
    check(expected.issubset({path.name for path in swift_files}), "all required Swift files exist")

    pairs = {")": "(", "]": "[", "}": "{"}
    for path in swift_files:
        source = path.read_text(encoding="utf-8")
        clean = strip_swift(source)
        stack: list[tuple[str, int]] = []
        balance_ok = True
        for offset, char in enumerate(clean):
            if char in "([{":
                stack.append((char, offset))
            elif char in ")]}":
                if not stack or stack[-1][0] != pairs[char]:
                    failures.append(f"{path.name}: unmatched {char!r} at offset {offset}")
                    balance_ok = False
                    break
                stack.pop()
        if balance_ok and stack:
            failures.append(f"{path.name}: unclosed brackets {stack[-3:]}")
            balance_ok = False
        check(balance_ok, f"{path.name} brackets balanced")


def validate_layout() -> None:
    print("\n[Layout]")
    check((ROOT / "clients" / "ios" / "README.md").is_file(), "clients/ios/README.md exists")
    check((ROOT / "docs" / "ios-build.md").is_file(), "docs/ios-build.md exists")
    check(
        not any((ROOT / "clients" / "ios").rglob("*.xcodeproj")),
        "no committed .xcodeproj (generated by XcodeGen)",
    )
    check((ROOT / ".github" / "workflows" / "build-ios.yml").is_file(), "workflow exists")


def main() -> int:
    print(f"PadScreen iOS validation, repo root: {ROOT}")
    validate_layout()
    validate_yaml()
    validate_assets()
    validate_swift()

    print("\n[Summary]")
    for note in notes:
        print(f"  note {note}")
    if failures:
        print(f"FAILED: {len(failures)} problem(s)")
        for failure in failures:
            print(f"  - {failure}")
        return 1
    print("All checks passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
