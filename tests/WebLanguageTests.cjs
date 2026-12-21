// Requires playwright-core and Edge. The page and mock PC communicate only in this test context.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright-core');
const html = fs.readFileSync(path.join(__dirname, '../src/PadScreen.Windows/web/index.html'), 'utf8');
const shots = process.env.PADSCREEN_TEST_SHOTS;
async function run() {
  const browser = await chromium.launch({channel: 'msedge', headless: true});
  const messages = [], errors = [];
  let sockets = 0;
  try {
    const page = await browser.newPage({locale: 'en-US', viewport: {width: 1180, height: 820}});
    page.setDefaultTimeout(6000);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', route => route.request().resourceType() === 'document'
      ? route.fulfill({contentType:'text/html; charset=utf-8', body:html}) : route.fulfill({status:204}));
    await page.routeWebSocket('**/ws?*', ws => {
      sockets++;
      ws.onMessage(data => messages.push(JSON.parse(data)));
      ws.send(JSON.stringify({t:'hello', name:'工作室 PC', monitor:'DISPLAY1', w:1920, h:1080,
        monitors:[{name:'DISPLAY1',primary:true,label:'DISPLAY1 · 主屏'},
          {name:'DISPLAY2',primary:false,virtual:true,label:'DISPLAY2 · 虚拟'}],
        settings:{mode:'mirror',quality:66,fps:60,maxw:1920,display:'DISPLAY1'}}));
    });
    const lang = () => page.locator('html').getAttribute('lang');
    const shot = async name => { if (shots) {
      await page.waitForTimeout(730);
      await page.screenshot({path:path.join(shots,name+'.png')});
    }};
    const gui = async id => (await page.locator('#'+id).innerText()).trim();
    await page.goto('http://padscreen.test/');
    assert.equal(await page.inputValue('#qualityRange'),'60');
    assert.equal(await gui('qualityVal'),'60');
    assert.equal(await lang(), 'en', 'Follow the browser language on an unsaved device');
    assert.equal(await page.locator('#language option').count(),34);
    for (const tag of ['ja','ar','es','pt-BR','zh-Hant','de']) {
      await page.selectOption('#language',tag);
      assert.equal(await lang(),tag);
      assert.equal(await page.inputValue('#settingsLanguage'),tag);
      assert.equal(await page.locator('#connectScreen').getAttribute('dir'),tag==='ar'?'rtl':'ltr');
    }
    await page.selectOption('#language','system');
    assert.match(await gui('connectBtn'), /Connect/);
    assert.match(await page.locator('#pin').getAttribute('aria-label'), /PIN/);
    await shot('desktop-en');
    await page.fill('#pin', '12');
    await page.click('#connectBtn');
    assert.match(await gui('error'), /PIN/);
    await page.selectOption('#language', 'zh');
    assert.match(await lang(), /^zh/);
    assert.match(await gui('error'), /请输入/);
    assert.equal(await page.inputValue('#pin'), '12');
    await page.reload();
    assert.match(await lang(), /^zh/);
    assert.equal(await page.inputValue('#language'), 'zh');
    await page.setViewportSize({width:390,height:844});
    await shot('mobile-zh');
    await page.selectOption('#language', 'en');
    await shot('mobile-en');
    assert.equal(await page.evaluate(()=>document.getElementById('connectScreen').scrollWidth <= innerWidth+1),true);
    await page.fill('#pin','4321');
    await page.click('#connectBtn');
    await page.click('#settingsBtn');
    await page.click('[data-fps="45"]');
    await page.click('[data-smode="extend"]');
    await page.locator('#qualityRange').evaluate(node => {
      node.value='76'; node.dispatchEvent(new Event('input'));
    });
    assert.match(await page.locator('#displaySelect option').last().innerText(),/Virtual/);
    await shot('settings-en');
    await page.selectOption('#settingsLanguage','zh');
    assert.equal(await gui('settingsApply'),'应用');
    assert.match(await gui('modeHint'),/扩展/);
    assert.equal(await page.inputValue('#displaySelect'),'DISPLAY2');
    assert.equal(await page.inputValue('#qualityRange'),'76');
    assert.equal(await page.locator('#fpsSeg .on').innerText(),'45');
    assert.equal(await gui('hostName'),'工作室 PC');
    assert.equal(sockets,1);
    assert.equal(messages.filter(m=>m.t==='settings').length,0);
    await page.selectOption('#settingsLanguage','system');
    assert.equal(await lang(), 'en');
    assert.equal(await page.inputValue('#language'),'system');
    await page.click('#settingsApply');
    await page.waitForTimeout(100);
    assert.deepEqual(messages.filter(m=>m.t==='settings'),[
      {t:'settings',fps:45,maxw:1920,quality:76,mode:'extend',display:'DISPLAY2'}
    ]);
    await page.addInitScript(() => {
      Object.defineProperty(navigator,'language',{get:()=> 'zh-TW'});
      Object.defineProperty(navigator,'languages',{get:()=> ['zh-TW','en']});
      Object.defineProperty(window,'localStorage',{get(){throw new Error('disabled');}});
    });
    await page.reload();
    assert.equal(await lang(),'zh-Hant');
    await page.selectOption('#language','en');
    assert.equal(await lang(),'en');
    assert.deepEqual(errors,[]);
    console.log('PASS: browser system and explicit languages, persistence, PIN, accessible labels, display names, settings draft, unchanged session and wire format, blocked storage.');
  } finally { await browser.close(); }
}
run().catch(e=>{ console.error(e); process.exitCode=1; });
