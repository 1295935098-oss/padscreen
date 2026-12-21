"""Exercise the signed release on the disposable GitHub Android emulator only."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import base64
import hashlib
import io
import json
import os
import re
import socket
import struct
import subprocess
import threading
import time
import urllib.parse
import xml.etree.ElementTree as ET

assert os.environ.get("GITHUB_ACTIONS") == "true"
assert os.environ.get("ANDROID_SERIAL") == "emulator-5554"
SERIAL = os.environ["ANDROID_SERIAL"]
PACKAGE = "com.padscreen.android"
ACTIVITY = PACKAGE + "/.MainActivity"
shots = Path("emulator-results")
shots.mkdir(exist_ok=True)
frames = [Path("test-frame-%d.jpg"%n).read_bytes() for n in range(1,6)]
assert all(frame.startswith(b"\xff\xd8") for frame in frames)
PORT = 8765
attempts = 0
sessions = 0
checks = 0
active = set()
lock = threading.Lock()
pin = "4729"  # synthetic test server only


def ws_record(opcode, payload):
    length = len(payload)
    if length < 126:
        return bytes([128 | opcode, length]) + payload
    if length < 65536:
        return bytes([128 | opcode, 126]) + struct.pack(">H", length) + payload
    return bytes([128 | opcode, 127]) + struct.pack(">Q", length) + payload


class Peer(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def http(self, status, obj):
        content = json.dumps(obj).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(content)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(content)
        self.close_connection = True

    def do_GET(self):
        global attempts, sessions, checks
        path = urllib.parse.urlsplit(self.path)
        if self.path == "/api/info":
            checks += 1
            return self.http(200, {
                "app": "PadScreen", "version": "1.0.10", "protocol": 1,
                "server": {"platform": "windows", "port": PORT},
                "codec": "jpeg", "auth": "pin", "endpoints": {"websocket": "/ws"}
            })
        if path.path != "/ws":
            return self.http(404, {})
        query = urllib.parse.parse_qs(path.query)
        attempts += 1
        if query.get("pin") != [pin] or query.get("client") != ["android"]:
            return self.http(401, {})
        key = self.headers["Sec-WebSocket-Key"]
        digest = hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()
        self.send_response_only(101, "Switching Protocols")
        self.send_header("Upgrade", "websocket")
        self.send_header("Connection", "Upgrade")
        self.send_header("Sec-WebSocket-Accept", base64.b64encode(digest).decode())
        self.end_headers()
        self.close_connection = True
        s = self.connection
        with lock:
            sessions += 1
            frame = frames[(sessions - 1) % len(frames)]
            active.add(s)
        try:
            hello = {
                "t":"hello", "proto":1, "codec":"jpeg", "name":"Test PC", "platform":"windows",
                "w":800, "h":480, "clientKind":"android", "transport":"wired",
                "settings":{"fps":60, "maxw":1920, "quality":72, "mode":"mirror"},
                "monitors":[{"name":"DISPLAY1", "primary":True, "w":800, "h":480}]
            }
            s.sendall(ws_record(1, json.dumps(hello).encode()))
            import select
            def read(n):
                data = self.rfile.read(n)
                if len(data) != n:
                    raise EOFError
                return data
            while True:
                s.sendall(ws_record(2, frame))
                if not select.select([s], [], [], 0.14)[0]:
                    continue
                op, flags = read(2)
                length = flags & 127
                if length == 126:
                    length = int.from_bytes(read(2), "big")
                if length == 127:
                    length = int.from_bytes(read(8), "big")
                if length > 65536:
                    return
                mask = read(4) if flags & 128 else bytes(4)
                payload = bytes(c ^ mask[i % 4] for i,c in enumerate(read(length)))
                if op & 15 == 9:
                    s.sendall(ws_record(10, payload))
                elif op & 15 == 8:
                    s.sendall(ws_record(8, payload))
                    return
        except (EOFError, OSError):
            pass
        finally:
            with lock:
                active.discard(s)


def close_streams():
    with lock:
        for s in active:
            try:
                s.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass


def adb(*args, timeout=18, binary=False):
    result = subprocess.run(["adb", "-s", SERIAL, *map(str,args)], capture_output=True, timeout=timeout)
    if result.returncode:
        raise RuntimeError("ADB step failed: " + str(args[0]) + " " +
                           result.stderr.decode(errors="ignore")[:140])
    return result.stdout if binary else result.stdout.decode(errors="replace")


def sh(*args):
    return adb("shell", *args)


def eventually(test, reason, timeout=22):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        match = test()
        if match:
            return match
        time.sleep(.35)
    visible = screen()
    print("Visible IDs on failure", sorted(visible.keys())[:45], flush=True)
    for name in ("languageButton", "applySettingsButton", "btnFps45"):
        if name in visible:
            print(name, visible[name].get("text"), visible[name].get("bounds"), flush=True)
    raise AssertionError(f"{reason}. Port checks={checks}, attempts={attempts}, sessions={sessions}")


def screen(by_text=False):
    try:
        xml = adb("exec-out", "uiautomator", "dump", "/dev/tty", timeout=12)
        i = xml.find("<hierarchy")
        j = xml.find("</hierarchy>")
        if i == -1 or j == -1:
            return {}
        root = ET.fromstring(xml[i:j+12])
        # Some resource-constrained runners display the system boot ANR
        # dialog after startup. Wait only on that system dialog. An ANR of
        # the actual app is always fatal to this test.
        nodes = list(root.iter("node"))
        titles = [n.get("text","").replace("’","'") for n in nodes]
        if any("viewing full screen" in t.lower() for t in titles):
            got_it = next((n for n in nodes if n.get("text","").lower()=="got it" and
                           n.get("package","") in {"android","com.android.systemui",PACKAGE}), None)
            if got_it is not None:
                print("Acknowledging Android first-use fullscreen hint", flush=True)
                bounds_tap(got_it.attrib)
                time.sleep(.8)
                return {}
        if any("PadScreen isn't responding" in t for t in titles):
            raise AssertionError("Application ANR")
        if "Process system isn't responding" in titles or "Messages isn't responding" in titles:
            wait = next((n for n in nodes if n.get("resource-id","") == "android:id/aerr_wait" and
                         n.get("text","").lower() == "wait"),None)
            if wait is not None:
                print("Android system busy; waiting for unrelated emulator services", flush=True)
                bounds_tap(wait.attrib)
                time.sleep(2)
                return {}
        if by_text:
            return {a.get("text"): a.attrib for a in nodes
                    if a.get("package") == PACKAGE and a.get("text")}
        return {a.get("resource-id","").split("/")[-1]:a for a in root.iter("node")
                if a.get("package") == PACKAGE and a.get("resource-id","")}
    except (ET.ParseError, subprocess.TimeoutExpired):
        return {}


def node(name, pattern=None):
    def read():
        n = screen().get(name)
        if n is not None and (pattern is None or pattern in n.get("text","")):
            return n.attrib
    return eventually(read, "Missing UI element "+name)


def tap(name):
    a = node(name)
    bounds_tap(a)


def bounds_tap(a):
    x, y, x2, y2 = map(int, re.findall(r"\d+", a["bounds"]))
    assert x2 > x and y2 > y
    sh("input", "tap", (x+x2)//2, (y+y2)//2)


def choose_language(label):
    tap("languageButton")
    # Android may scroll the checked row to the top of a short landscape
    # dialog. UIAutomator exposes only visible list rows. Navigate the real
    # list, without assuming all choices fit on screen at the same time.
    names = ["简体中文","English","繁體中文","العربية","বাংলা","Čeština","Dansk","Deutsch",
             "Ελληνικά","Español","فارسی","Suomi","Français","עברית","हिन्दी","Magyar",
             "Bahasa Indonesia","Italiano","日本語","한국어","Bahasa Melayu","Nederlands",
            "Polski","Português (Portugal)","Português (Brasil)","Română","Русский","Svenska",
             "ไทย","Filipino","Türkçe","Українська","Tiếng Việt"]
    def find_option():
        visible = screen(by_text=True)
        row = visible.get(label)
        options = [(i, list(map(int, re.findall(r"\d+", visible[name]["bounds"]))))
                   for i, name in enumerate(names) if name in visible and
                   visible[name].get("class","").endswith("CheckedTextView")]
        if row and row.get("class","").endswith("CheckedTextView"):
            print("Picker target", label, row["bounds"], "selected", [k for k in names if k in visible and visible[k].get("checked")=="true"], flush=True)
            return row
        if len(options) > 1:
            x = sum(options[0][1][::2]) // 2
            top, bottom = options[0][1][1]+10, options[-1][1][3]-10
            if names.index(label) > options[-1][0]:
                top, bottom = bottom, top
            print("Scroll language list from visible rows",options[0][0],options[-1][0],"to",label,flush=True)
            sh("input","swipe",x,top,x,bottom,700)
            time.sleep(.7)
        elif visible:
            print("Visible language rows", [n for n in names if n in visible], flush=True)
    choice = eventually(find_option, "Missing language "+label, timeout=36)
    bounds_tap(choice)
    time.sleep(.8)
    print("Application locale",sh("cmd","locale","get-app-locales",PACKAGE).strip()[:110], flush=True)


def snapshot(name):
    path = shots/(name+".png")
    path.write_bytes(adb("exec-out", "screencap", "-p", binary=True))
    return path


def usb(connected):
    if connected: adb("reverse","tcp:8765","tcp:8765")
    else: adb("reverse","--remove","tcp:8765")


def enter(value):
    tap("pinInput")
    sh("input","text",value)
    sh("input","keyevent","KEYCODE_ESCAPE")
    tap("connectButton")


def restart():
    sh("am","force-stop",PACKAGE)
    time.sleep(.6)
    sh("am","start","-W","-n",ACTIVITY)


def verify_frame(name):
    time.sleep(1.6)
    deadline = time.monotonic()+35
    while True:
        image = snapshot(name)
        result = subprocess.run(["java", "-Djava.awt.headless=true", "TestPicture", str(image),
                                 str(sessions)], capture_output=True, text=True)
        if result.returncode == 0:
            print("Verified frame for session", sessions, flush=True)
            return
        if time.monotonic() >= deadline:
            raise AssertionError(result.stderr[:300])
        screen()
        time.sleep(1)

def main():
    global pin
    assert sh("getprop","ro.kernel.qemu").strip() == "1" or sh("getprop","ro.boot.qemu").strip() == "1"
    for key in ("window_animation_scale","transition_animation_scale","animator_duration_scale"):
        sh("settings","put","global",key,"0")
    # A fresh emulator overlays the first fullscreen session with a tutorial.
    # Set the Android onboarding flag before launching the app, so TestPicture
    # checks the original pixels rather than a dimmed screenshot.
    sh("settings","put","secure","immersive_mode_confirmations","confirmed")
    sh("settings","put","secure","show_ime_with_hard_keyboard","0")
    sh("wm","size","828x1792")
    sh("wm","density","300")
    sh("settings","put","system","screen_off_timeout","900000")
    sh("input","keyevent","KEYCODE_WAKEUP")
    sh("wm","dismiss-keyguard")
    time.sleep(14)
    screen()
    print("System startup complete", flush=True)
    assert "Success" in adb("install","-r","signed.apk",timeout=90)
    restart()
    node("wireTab", "USB cable")
    tap("manualTab")
    choose_language("日本語")
    node("languageButton","日本語")
    choose_language("English")
    node("manualTab","Manual")
    print("PASS scrollable language list and Japanese controls", flush=True)
    choose_language("简体中文")
    assert node("manualTab","手动")["selected"] == "true"
    restart()
    node("wireTab","USB 有线")
    choose_language("English")
    node("manualTab","Manual")
    print("PASS locale change preserves the chosen tab and survives cold start", flush=True)
    assert node("wireTab")["selected"] == "true"
    assert node("rememberWire")["checked"] == "true"
    snapshot("01-usb")
    print("PASS install signed release; USB first launch", flush=True)
    tap("manualTab")
    node("hostInput")
    snapshot("02-manual")
    tap("wireTab")
    node("openTether")
    print("PASS manual fallback and switch back to USB", flush=True)
    tap("connectButton")
    eventually(lambda: "com.android.settings" in sh("dumpsys","activity","activities").split("mResumedActivity:")[-1][:650] or
               "com.android.settings" in sh("dumpsys","window","windows"), "system settings not opened")
    usb(True)
    sh("input","keyevent","KEYCODE_BACK")
    node("wireStatus","127.0.0.1")
    snapshot("03-discovered")
    assert checks >= 1 and attempts == 0
    print("PASS one-tap settings, detection on return, no credentials in discovery", flush=True)
    enter("1111")
    eventually(lambda: attempts == 1, "wrong PIN request")
    node("errorText", "PIN")
    time.sleep(2.3)
    assert attempts == 1 and sessions == 0
    snapshot("04-rejected")
    print("PASS rejected PIN does not loop",flush=True)
    enter(pin)
    eventually(lambda: sessions == 1, "manual first pairing")
    verify_frame("05-first")
    print("PASS four-digit pairing and actual frame pixels", flush=True)
    sh("input","tap","414","896")
    tap("settingsButton")
    tap("btnFps45")
    choose_language("简体中文")
    node("applySettingsButton", "应用")
    assert node("btnFps45")["selected"] == "true"
    choose_language("English")
    node("applySettingsButton", "Apply")
    assert node("btnFps45")["selected"] == "true"
    tap("closeSettingsButton")
    verify_frame("05-language")
    assert sessions == 1, "Changing language interrupted the active session"
    print("PASS draft settings, video and transport preserved in both languages", flush=True)
    usb(False)
    close_streams()
    time.sleep(3.5)
    assert sessions == 1
    usb(True)
    eventually(lambda: sessions == 2, "automatic reconnect while streaming")
    verify_frame("06-reconnected")
    print("PASS cable tunnel loss and in-stream re-pair", flush=True)
    # First-run Android can place its immersive tutorial above the back key.
    # Only acknowledge the system tutorial; don't dismiss application errors.
    screen()
    sh("input","keyevent","KEYCODE_BACK")
    node("wireTab")
    time.sleep(4)
    assert sessions == 2, "intentional disconnect was revoked"
    print("PASS intentional exit stays disconnected", flush=True)
    usb(False)
    time.sleep(5.5)
    usb(True)
    eventually(lambda: sessions == 3, "automatic replug while app visible")
    verify_frame("07-replug")
    print("PASS replug with remembered PIN", flush=True)
    restart()
    eventually(lambda: sessions == 4, "automatic launch with saved PIN")
    verify_frame("08-restart")
    print("PASS cold start autoconnect", flush=True)
    pin = "3386"
    was = attempts
    close_streams()
    eventually(lambda: attempts == was+1, "changed PIN")
    node("errorText", "PIN")
    time.sleep(3.5)
    assert attempts == was+1 and sessions == 4
    print("PASS changed PIN and no repeated retries", flush=True)
    tap("rememberWire")
    assert node("rememberWire")["checked"] == "false"
    enter(pin)
    eventually(lambda: sessions == 5, "session without saving PIN")
    verify_frame("09-once")
    restart()
    node("wireStatus","127.0.0.1")
    time.sleep(3.5)
    assert sessions == 5
    assert node("rememberWire")["checked"] == "false"
    print("PASS remember-PIN opt-out", flush=True)
    assert PACKAGE not in adb("logcat","-d","-b","crash")
    assert "ANR in " + PACKAGE not in adb("logcat","-d","ActivityManager:E","*:S")
    print(f"PASS no application crash. Completed {sessions} synthetic streams.", flush=True)


if __name__ == "__main__":
    server = ThreadingHTTPServer(("127.0.0.1",PORT),Peer)
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        main()
    except Exception:
        try:
            snapshot("failure")
            print("Visible app views:", sorted(screen().keys()))
            print("Focused window:",[s.strip()[:220] for s in
                  sh("dumpsys","window","windows").splitlines() if "mCurrentFocus" in s or
                  "ImmersiveModeConfirmation" in s][:6])
            crash = adb("logcat","-d","-b","crash")
            print("\n".join(line for line in crash.splitlines() if PACKAGE in line or "Exception" in line)[:1000])
        except Exception:
            pass
        raise
    finally:
        server.shutdown()
        server.server_close()
        close_streams()
