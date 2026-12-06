#!/usr/bin/env python3
"""
PadScreen -> GitHub -> macOS Actions -> unsigned IPA

用法（PowerShell）：
    $env:GH_TOKEN = "ghp_xxx"
    python tools/push_to_github.py --repo 1295935098-oss/padscreen

只上传源码/文档，不上传 .tools、bin、obj、dist、截图缓存或任何 token。
默认创建私有仓库；加 --public 可创建公开仓库。
"""
from __future__ import annotations

import argparse
import base64
import json
import os
import socket
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

API = "https://api.github.com"
EXCLUDE_DIRS = {
    ".git", ".github/workflows/__pycache__", ".tools", ".tmp", ".appdata",
    ".nuget", ".dotnet-home", "bin", "obj", "dist", "__pycache__", "build",
    "node_modules", "art_dump",
}
EXCLUDE_SUFFIXES = {".pyc", ".pyo", ".log", ".tmp", ".swp", ".swo", ".ipa", ".zip"}
EXCLUDE_FILES = {"settings.json", "crash.log", "geometry.log", "perf.log", "gh_token.txt"}


def fail(message: str) -> None:
    print("ERROR: " + message, file=sys.stderr)
    sys.exit(1)


class GitHub:
    def __init__(self, token: str):
        self.token = token

    def request(self, method: str, path: str, data=None, raw=False, timeout=60):
        url = path if path.startswith("http") else API + path
        body = None
        headers = {
            "Authorization": "Bearer " + self.token,
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "PadScreen-Builder",
        }
        if data is not None:
            body = json.dumps(data).encode("utf-8")
            headers["Content-Type"] = "application/json"

        last_error = None
        for attempt in range(1, 5):
            req = urllib.request.Request(url, data=body, headers=headers, method=method)
            try:
                with urllib.request.urlopen(req, timeout=timeout) as resp:
                    payload = resp.read()
                    if raw:
                        return payload
                    if resp.status == 204:
                        return {"_ok": True}
                    return json.loads(payload.decode("utf-8")) if payload else {"_ok": True}
            except urllib.error.HTTPError as e:
                detail = e.read().decode("utf-8", "replace")
                if e.code == 404:
                    return None
                if e.code in (429, 500, 502, 503, 504) and attempt < 4:
                    time.sleep(2 * attempt)
                    last_error = f"HTTP {e.code}"
                    continue
                fail(f"{method} {path} -> HTTP {e.code}\n{detail[:1500]}")
            except (urllib.error.URLError, TimeoutError, socket.timeout) as e:
                last_error = str(e)
                if attempt < 4:
                    print(f"  network timeout ({attempt}/4), retrying: {path}")
                    time.sleep(2 * attempt)
                    continue
                fail(f"{method} {path} -> {e}")
        fail(f"{method} {path} -> failed after retries: {last_error}")


def collect_files(root: Path):
    files = []
    for path in root.rglob("*"):
        if not path.is_file():
            continue
        rel = path.relative_to(root)
        parts = set(rel.parts)
        if parts & EXCLUDE_DIRS:
            continue
        if path.suffix.lower() in EXCLUDE_SUFFIXES:
            continue
        if path.name in EXCLUDE_FILES:
            continue
        # 不提交 Xcode 生成物
        if ".xcodeproj" in str(rel):
            continue
        if path.stat().st_size > 40 * 1024 * 1024:
            print(f"skip large file: {rel}")
            continue
        files.append((str(rel).replace("\\", "/"), path))
    files.sort(key=lambda item: item[0])
    return files


def ensure_repo(gh: GitHub, repo: str, public: bool):
    info = gh.request("GET", f"/repos/{repo}")
    if info:
        print(f"repo exists: {info['full_name']} (default branch {info['default_branch']})")
        return info
    owner, name = repo.split("/", 1)
    me = gh.request("GET", "/user")
    body = {
        "name": name,
        "private": not public,
        "auto_init": True,
        "has_issues": False,
        "has_wiki": False,
        "description": "PadScreen - 把平板/手机变成 Windows 的第二块屏（无线 / USB-C 有线 / 扩展屏 / 触控回传）",
    }
    if owner == me["login"]:
        info = gh.request("POST", "/user/repos", body)
    else:
        info = gh.request("POST", f"/orgs/{owner}/repos", body)
    if not info:
        fail("创建仓库失败")
    print(f"repo created: {info['full_name']} private={info['private']}")
    return info


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default="1295935098-oss/padscreen")
    parser.add_argument("--root", default=str(Path(__file__).resolve().parents[1]))
    parser.add_argument("--public", action="store_true")
    parser.add_argument("--no-trigger", action="store_true")
    parser.add_argument("--message", default="PadScreen: sync source")
    args = parser.parse_args()

    token = os.environ.get("GH_TOKEN", "").strip()
    if not token:
        fail("请先设置环境变量 GH_TOKEN（不要写进文件）。")

    root = Path(args.root).resolve()
    if not (root / "clients" / "ios" / "project.yml").exists():
        fail(f"项目根目录不对：{root}")

    gh = GitHub(token)
    me = gh.request("GET", "/user")
    print(f"logged in as {me['login']}")

    repo_info = ensure_repo(gh, args.repo, args.public)
    branch = repo_info.get("default_branch") or "main"

    ref = gh.request("GET", f"/repos/{args.repo}/git/ref/heads/{branch}")
    if not ref:
        fail(f"分支不存在：{branch}")
    parent = ref["object"]["sha"]
    commit = gh.request("GET", f"/repos/{args.repo}/git/commits/{parent}")
    base_tree = commit["tree"]["sha"]

    files = collect_files(root)
    print(f"uploading {len(files)} files with Git Data API ...")
    entries = []
    for index, (rel, path) in enumerate(files, 1):
        data = path.read_bytes()
        blob = gh.request("POST", f"/repos/{args.repo}/git/blobs", {
            "content": base64.b64encode(data).decode("ascii"),
            "encoding": "base64",
        })
        entries.append({"path": rel, "mode": "100644", "type": "blob", "sha": blob["sha"]})
        if index % 10 == 0 or index == len(files):
            print(f"  {index}/{len(files)}  {rel}", flush=True)

    tree = gh.request("POST", f"/repos/{args.repo}/git/trees", {
        "base_tree": base_tree,
        "tree": entries,
    })
    new_commit = gh.request("POST", f"/repos/{args.repo}/git/commits", {
        "message": args.message,
        "tree": tree["sha"],
        "parents": [parent],
    })
    gh.request("PATCH", f"/repos/{args.repo}/git/refs/heads/{branch}", {
        "sha": new_commit["sha"],
        "force": False,
    })
    print(f"pushed commit {new_commit['sha'][:10]} -> {args.repo}@{branch}")
    print(f"repo: https://github.com/{args.repo}")

    if args.no_trigger:
        return

    print("triggering iOS workflow ...")
    for attempt in range(1, 8):
        result = gh.request("POST", f"/repos/{args.repo}/actions/workflows/build-ios.yml/dispatches", {
            "ref": branch,
        })
        if result is not None:
            break
        print("  workflow not indexed yet, retrying ...")
        time.sleep(8)
    else:
        fail("触发工作流失败；请到 Actions 页面手动点 Run workflow。")
    print("workflow dispatched")


if __name__ == "__main__":
    main()
