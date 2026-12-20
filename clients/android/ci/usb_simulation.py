"""Synthetic tether adapter test. Runs on an isolated Android emulator only.
The signed APK is unmodified. The test uses neither adb reverse nor a real LAN.
"""
import os
import time
from pathlib import Path
import emulator_smoke as qa

peer = 'com.padscreen.usbfixture'
sh = qa.sh
adb = qa.adb
eventually = qa.eventually


def log():
    return adb('logcat','-d','-s','PadUsbFixture:I','*:S')


def start_peer(number, host):
    sh("am","instrument","-e","round",str(number), peer+"/.Peer")
    eventually(lambda:'READY '+host in log(), "local fixture unavailable", 12)


def no_tunnel():
    assert not adb("reverse","--list").strip(), "port forwarding must be absent"


def main():
    # The ephemeral, stock AOSP debug image lets us provision a local dummy
    # adapter. Never attempt this on personal hardware or connect to a real LAN.
    assert os.environ.get('GITHUB_ACTIONS') == 'true' and qa.SERIAL == 'emulator-5554'
    assert sh("getprop","ro.kernel.qemu").strip() == "1" or sh("getprop","ro.boot.qemu").strip() == "1"
    assert sh("getprop","ro.debuggable").strip() == "1"
    no_tunnel()
    adb("root")
    adb("wait-for-device",timeout=40)
    assert sh("id","-u").strip()=="0"
    try:
        assert 'rndis0' not in sh('ip','link','show')
        sh("ip","link","add","rndis0","type","dummy")
        sh("ip","link","set","rndis0","up")
        sh("ip","addr","add","192.168.202.1/29","dev","rndis0")
        sh("ip","addr","add","192.168.202.2/32","dev","lo")
        sh("ip","addr","add","192.168.202.6/32","dev","lo")
        assert "192.168.202.1/29" in sh("ip","-4","addr","show","dev","rndis0")
    finally:
        adb("unroot")
        adb("wait-for-device",timeout=40)
    assert sh("id","-u").strip()!="0"
    print("PASS provisioned a synthetic rndis0 adapter, returned to normal privileges",flush=True)
    no_tunnel()
    for key in ("window_animation_scale","transition_animation_scale","animator_duration_scale"):
        sh("settings","put","global",key,"0")
    sh("settings","put","secure","show_ime_with_hard_keyboard","0")
    sh("settings","put","system","screen_off_timeout","900000")
    sh("wm","size","828x1792")
    sh("wm","density","300")
    sh("input","keyevent","KEYCODE_WAKEUP")
    sh("wm","dismiss-keyguard")
    assert "Success" in adb("install","-r","signed.apk",timeout=90)
    helper=str(Path(os.environ["RUNNER_TEMP"])/"local-test-peer"/"peer.apk")
    assert "Success" in adb("install","-r",helper,timeout=90)
    time.sleep(12)
    qa.screen()
    start_peer(1, "192.168.202.2")
    qa.restart()
    label=qa.node("wireStatus","192.168.202.2")["text"]
    assert "USB 共享" in label or "USB tethering" in label
    assert "INFO 192.168.202.2" in log() and 'PAIRED' not in log()
    qa.snapshot("usb-discovery")
    print("PASS discovered simulated USB sharing with no forwarding and no PIN in discovery",flush=True)
    qa.enter("4729")
    eventually(lambda:'PAIRED 192.168.202.2' in log(),"USB pairing")
    qa.sessions=1
    qa.verify_frame("usb-first")
    print("PASS service check, authenticated WebSocket and first picture from source address 192.168.202.1",flush=True)
    sh("am","force-stop",peer)
    time.sleep(3)
    start_peer(2,"192.168.202.6")
    eventually(lambda:'PAIRED 192.168.202.6' in log(),"changed lease rediscovery",40)
    qa.sessions=2
    qa.verify_frame("usb-changed-lease")
    print("PASS changed wired peer address from .2 to .6 and verified a new JPEG",flush=True)
    qa.restart()
    eventually(lambda:log().count("PAIRED 192.168.202.6")>=2,"remembered peer")
    qa.verify_frame("usb-remembered")
    no_tunnel()
    assert qa.PACKAGE not in adb("logcat","-d","-b","crash")
    assert "ANR in "+qa.PACKAGE not in adb("logcat","-d","ActivityManager:E","*:S")
    print("PASS cold-start USB auto-pair; no ADB reverse, no app crash or ANR",flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        try:
            qa.snapshot("usb-failure")
            print("Visible app views:", sorted(qa.screen().keys()))
            print(log()[-1100:])
            print(adb("logcat","-d","-b","crash")[-700:])
        except Exception:
            pass
        raise
