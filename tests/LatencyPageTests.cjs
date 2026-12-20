const assert = require("node:assert/strict");
const fs = require("node:fs"), path = require("node:path");
const vm = require("node:vm");
const html = fs.readFileSync(path.join(__dirname, "../tools/latency.html"),"utf8");
assert(!/\b(?:fetch|XMLHttpRequest|WebSocket)\b|\bhttps?:\/\//.test(html));
const script = html.split("<script>")[1].split("</script>")[0];
let raf;
const elements = {};
const canvas = {fillRect(){},fillText(){},strokeRect(){}};
const get = id => elements[id] ??= {
  clientWidth:1536, clientHeight:510, value:id==="rate"?"240 FPS":"",
  getContext:()=>canvas, style:{}, setAttribute(key,val){this[key]=val;}
};
const context = vm.createContext({
  document:{getElementById:get,addEventListener(){}},
  window:{devicePixelRatio:1.5,addEventListener(){}},
  requestAnimationFrame:cb=>{raf=cb;}
});
vm.runInContext(script,context);
assert.equal(get("result").textContent,"每个相机帧约 4.17 ms");
get("values").value = "2,3，4,1";
get("values").oninput();
assert.match(get("result").textContent,/10\.42 ms.*16\.67 ms/);
get("rate").value = "120 FPS";
get("rate").onchange();
assert.match(get("result").textContent,/20\.83 ms.*33\.33 ms/);
get("values").value = "invalid";
get("values").oninput();
assert.match(get("result").textContent,/请输入/);
for (let i=0;i<60;i++) raf(i*1000/60);
get("pause").onclick();
raf(7000);
assert.equal(vm.runInContext("frame",context),60);
get("wide").onclick();
assert.equal(get("wide")["aria-pressed"],"true");
get("pause").onclick();
raf(12000);
assert.equal(vm.runInContext("frame",context),61);
assert(vm.runInContext("previousTime",context)<1050);
get("small").onclick();
assert.equal(get("small")["aria-pressed"],"true");
const report = vm.runInContext("summarizeLog", context);
assert.match(report("not a log"),/没有/);
assert.match(report("codec=TurboJPEG size=1920x1080 sentFps=60"),/JPEG/);
const line = "size=2560x1600 codec=AMF-H264 sentFps=60.0 freshFps=60.0 videoSamples=10 rxMetalP50=5.0 sourceMetalLo50=11.0 sourceMetalHi50=13.0";
assert.match(report(line),/11\.0.*13\.0/);
assert.match(report(line),/2560×1600/);
const measured=line+" target=60 quality=66 sendOver25=2 sendSamples=60 displayFps=58.5 sentPatches=50";
assert.match(report(measured),/显示 58\.5 FPS/);
assert.match(report(measured),/25 ms.*2.*60/);
assert.match(report(measured),/局部更新 50/);
assert.doesNotMatch(report(measured+"\n"+line+" target=60 quality=70"),/显示 58\.5 FPS/);
assert.doesNotMatch(report(measured.replace("target=60","target=30")),/25 ms/);
assert.doesNotMatch(report(measured.replace("displayFps=58.5","displayFps=-1")),/显示 -1/);
assert.doesNotMatch(report(line+"\nsize=1920x1080 codec=AMF-H264 sentFps=60 freshFps=59"),/11\.0/);
assert.doesNotMatch(report(line.replace("freshFps=60.0","freshFps=2.1")),/11\.0/);
console.log("Offline camera-frame measurements, units, invalid input and mode switches passed.");
