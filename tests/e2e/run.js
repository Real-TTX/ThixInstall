// Browser checks of ThixInstall.Cloud against a running stack: the setup assistant (or the sign-in), the start page of a visitor (pick apps, a
// ready-packed set, the search, pack them, the page of the package, the page as a template), the Mat apps with MatLauncher as their companion, a device through the API (enroll, inventory, an action sent from the browser and finished by the device), the pages of the
// administration, at desktop width and at 390 px, light and dark. Screenshots go to SHOTS (default: tests/e2e/shots); LOOK at them.
//
//   cd tests/e2e && npm install && node run.js http://localhost:4955
//
// The test accounts (local development only, see docs/CLOUD.md): ADMIN_USER / ADMIN_PASSWORD, USER_NAME / USER_PASSWORD.
'use strict';

const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright-core');

const base = (process.argv[2] || 'http://localhost:4955').replace(/\/$/, '');
const shots = process.env.SHOTS || path.join(__dirname, 'shots');
const admin = { user: process.env.ADMIN_USER || 'admin', password: process.env.ADMIN_PASSWORD || 'ThixInstall-Admin-2026', name: 'Matthias Admin' };
const person = { user: process.env.USER_NAME || 'anna', password: process.env.USER_PASSWORD || 'Anna-Test-2026', name: 'Anna Beispiel' };

let failures = 0;
function check(condition, message) {
  if (condition) { console.log('  ok   ' + message); } else { failures++; console.log('  FAIL ' + message); }
}

async function api(method, route, token, body) {
  const headers = { 'User-Agent': 'ThixInstall/e2e (windows)', 'X-ThixInstall-Protocol': '1' };
  if (token) headers.Authorization = 'Bearer ' + token;
  let payload;
  if (body !== undefined) { headers['Content-Type'] = 'application/json'; payload = JSON.stringify(body); }
  const response = await fetch(base + route, { method, headers, body: payload });
  const type = response.headers.get('content-type') || '';
  const data = type.includes('json') ? await response.json() : await response.text();
  return { status: response.status, data, headers: response.headers };
}

async function shot(page, name) {
  await page.waitForTimeout(300);
  await page.screenshot({ path: path.join(shots, name + '.png'), fullPage: true });
}

async function signIn(page, who) {
  await page.goto(base + '/Account/Login');
  await page.fill('#UserName', who.user);
  await page.fill('#Password', who.password);
  await Promise.all([page.waitForNavigation(), page.click('#login-form button[type=submit]')]);
}

/** Chooses a value of a select picker of the toolkit (the real input is hidden). */
async function pick(page, input, value) {
  await page.evaluate(([selector, v]) => { window.MatUi.picker.set(document.querySelector(selector).closest('.mat-picker'), v); }, [input, value]);
}

/** Double clicks, Escape and the keyboard: the bar covers the end of the page and gives way to the result, nothing may get lost under it. */
async function keysAndClicks(browser, watch) {
  console.log('Keyboard and double clicks');
  const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, locale: 'de-DE' });
  const page = await context.newPage();
  watch(page);
  await page.route('**/download?platform=*', (route) => route.fulfill({ status: 204 }));
  await page.goto(base + '/?os=windows&apps=firefox,vlc');

  // every stop of the Tab key is to be seen: nothing lies over its middle
  const covered = async () => page.evaluate(() => {
    const on = document.activeElement;
    if (!on || on === document.body) { return null; }
    const row = on.closest('.ti-app, .ti-opt') || on;
    const box = row.getBoundingClientRect();
    const top = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
    return { name: row.dataset.name || row.id || row.textContent.trim().slice(0, 30), isCovered: !(top && (row.contains(top) || top.contains(row))) };
  });
  for (const key of ['Tab', 'Shift+Tab']) {
    const hidden = [];
    let stops = 0;
    for (let i = 0; i < 140; i++) {
      await page.keyboard.press(key);
      const stop = await covered();
      if (!stop) { break; }
      stops++;
      if (stop.isCovered) { hidden.push(stop.name); }
    }
    check(stops > 40 && !hidden.length, key + ': the focus is never under the bar or the head (' + stops + ' stops)' + (hidden.length ? ': ' + hidden.join(', ') : ''));
  }

  await page.evaluate(() => { document.activeElement.blur(); scrollTo(0, 40); });
  const names = await page.locator('#pack-open').boundingBox();
  await page.mouse.click(names.x + 20, names.y + 10);
  await page.keyboard.press('Escape');
  for (let i = 0; i < 3; i++) { await page.keyboard.press('Tab'); }
  check(await page.evaluate(() => scrollY) === 40, 'the page stays where it is while the bar is used');
  await page.focus('#pack-open');
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  await page.keyboard.press('Tab');
  check(await page.evaluate(() => !!document.activeElement.closest('#pack-pile')), 'opened with the keyboard, Tab goes into the list of the package');
  await page.fill('#picker-search', 'vlc');
  await page.keyboard.press('Escape');
  check(await page.inputValue('#picker-search') === '' && await page.locator('#pack-list').isVisible(), 'Escape clears the search and leaves the open list');
  await page.keyboard.press('Escape');
  check(await page.locator('#pack-list').isHidden(), 'the next one closes it');
  await page.evaluate(() => [...document.querySelectorAll('.ti-shelves .ti-app input:not(:checked)')].slice(0, 34).forEach((input) => input.click()));
  await page.focus('#pack-open');
  await page.keyboard.press('Enter');
  await page.focus('#pack-pile li:nth-last-child(2) button');
  await page.keyboard.press('Tab');
  check(!(await covered()).isCovered, 'a long list follows the focus');
  await page.goto(base + '/?os=windows&apps=firefox,vlc');
  await page.fill('#picker-search', 'qqqq');
  check(await page.textContent('#pack-say') === 'Nichts gefunden.', 'a search without a hit is said');
  await page.fill('#picker-search', '');

  const go = await page.locator('#pack-go').boundingBox();
  for (const at of [.2, .5, .8]) {
    const [x, y] = [go.x + go.width * at, go.y + go.height * .3];
    await page.mouse.click(x, y);
    await page.waitForSelector('#paket[data-state=ready]');
    await page.mouse.click(x, y);
    check(await page.locator('#pack-done').isVisible() && await page.getAttribute('#paket', 'data-state') === 'ready', 'a double click on the download keeps the result (' + at + ')');
    await page.waitForTimeout(550);
    await page.click('#pack-edit');
    check(await page.getAttribute('#paket', 'data-state') === 'open', 'and later "Paket ändern" works');
    await page.waitForTimeout(550);
  }

  await page.evaluate(() => { location.hash = 'optionen'; });
  await page.reload();
  check(await page.innerText('#pack-count') === '2 Apps', 'after a jump to the options the entry still has the package');
  await context.close();
}

/** The section of the Mat apps and MatLauncher, which comes along with the first of them. They come from the network: a cloud without them has no section. */
async function matApps(browser, watch) {
  console.log('The Mat apps');
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, locale: 'de-DE' });
  const page = await context.newPage();
  watch(page);
  const open = (query) => page.goto(base + '/?' + query);
  await open('os=windows');
  const keys = await page.locator('#mat-apps .ti-app[data-mat=app]').evaluateAll((list) => list.map((e) => e.dataset.key));
  if (keys.length < 2 || await page.locator('.ti-app[data-mat=launcher]').count() === 0) {
    console.log('  skip this cloud has no Mat apps (yet)');
    await context.close();
    return;
  }

  const onMac = await (await context.request.get(base + '/?os=macos')).text();
  const [first, second] = keys.filter((key) => onMac.includes('data-key="' + key + '"'));
  const launcher = 'matlauncher';
  const app = (key) => page.locator('.ti-app[data-key="' + key + '"]');
  const has = (key) => app(key).locator('input').isChecked();
  const takeOut = async (key) => {
    await page.click('#pack-open');
    await page.click('#pack-pile button[aria-label^="' + await app(key).getAttribute('data-name') + ' "]');
    if (await page.locator('#pack-list').isVisible()) { await page.keyboard.press('Escape'); }
  };
  const count = () => page.innerText('#pack-count');
  const along = page.locator('#pack-along');

  await app(first).click();
  check(await has(launcher) && await count() === '2 Apps', 'a click on the first Mat app brings MatLauncher along');
  check(await along.isVisible() && await along.innerText() === 'MatLauncher hält deine Mat-Apps aktuell.', 'and the bar says why');
  await app(second).click();
  await app(first).click();
  check(await has(launcher) && await has(second), 'it stays while there is a Mat app');
  await app(second).click();
  check(!await has(launcher) && await page.getAttribute('#paket', 'data-state') === 'empty', 'and leaves with the last one');

  await page.fill('#picker-search', await app(first).getAttribute('data-name'));
  await page.keyboard.press('Enter');
  check(await has(first) && await has(launcher), 'Enter in the search brings it too');
  await page.keyboard.press('Escape');
  await page.click('#pack-empty');

  const sets = page.locator('#mat-apps .ti-set');
  if (await sets.count() > 0) {
    await sets.first().click();
    check(await sets.first().getAttribute('aria-pressed') === 'true' && await has(launcher), 'and so does a set of Mat apps');
    await sets.first().click();
    check(await page.getAttribute('#paket', 'data-state') === 'empty', 'the set switched off takes it along');
  }

  await open('os=windows&apps=' + first);
  check(await has(launcher) && await along.isVisible(), 'and an address with a Mat app');
  await takeOut(first);
  check(!await has(launcher), 'there too it leaves with the last one');

  await app(first).click();
  await takeOut(launcher);
  check(!await has(launcher) && await has(first) && await along.isHidden(), 'it can be taken out');
  await app(second).click();
  check(!await has(launcher), 'and does not come back with the next Mat app');
  await Promise.all([page.waitForNavigation(), page.click('[data-os-link=macos]')]);
  check(await has(first) && !await has(launcher), 'not after a switch to macOS');
  await app(first).click();
  await app(first).click();
  check(!await has(launcher), 'not there with a click either');
  await Promise.all([page.waitForNavigation(), page.click('[data-os-link=windows]')]);
  check(await has(first) && !await has(launcher), 'and not back on Windows');

  // what was packed without it is a template without it
  await page.route('**/download?platform=*', (route) => route.fulfill({ status: 204 }));
  await page.click('#pack-go');
  await page.waitForSelector('#paket[data-state=ready]');
  const token = (await page.inputValue('#pack-link')).split('/').pop();
  const bundle = await api('GET', '/api/v1/bundles/' + token + '?arch=x64');
  check(!bundle.data.packages.some((p) => p.key === launcher), 'the server adds nothing to the package');
  await open('from=' + token);
  check(await has(first) && !await has(launcher), 'a template shows exactly the package');

  await page.click('#pack-empty');
  await app(first).click();
  check(await has(launcher), 'after "Leeren" it comes along again');
  await page.click('#pack-empty');
  await app(launcher).click();
  await app(first).click();
  await app(first).click();
  check(await has(launcher), 'picked by hand it stays after the last Mat app');
  await page.click('#pack-empty');

  // an empty package is a new one, also when it was emptied piece by piece
  await app(launcher).click();
  await app(launcher).click();
  await app(first).click();
  check(await has(launcher), 'taken out of a package that is empty then, it comes along with the next Mat app');
  await takeOut(launcher);
  await app(first).click();
  await app(second).click();
  check(await has(launcher), 'and so it does after the last app was taken out by hand');
  await page.click('#pack-empty');

  // Back shows the package as it was: what came along by itself, and what was taken out
  const away = async () => {
    await Promise.all([page.waitForNavigation(), page.click('[data-os-link=macos]')]);
    await page.goBack();
    await page.waitForTimeout(300);
  };
  await open('os=windows');
  await app(first).click();
  await away();
  check(await has(first) && await has(launcher) && !(await page.getAttribute('[data-os-link=macos]', 'href')).includes(launcher), 'after Back MatLauncher still counts as come along');
  await app(first).click();
  check(await page.getAttribute('#paket', 'data-state') === 'empty', 'and leaves with the last Mat app');
  await app('firefox').click();
  await app(first).click();
  await takeOut(launcher);
  await away();
  await app(first).click();
  await app(second).click();
  check(!await has(launcher) && await count() === '2 Apps', 'taken out before, it stays out after Back too');
  await open('os=windows');

  // the section: the most important ones first, all of them behind the button
  const total = await page.locator('#mat-apps .ti-app').count();
  check(await page.locator('#mat-apps .ti-app:visible').count() === total && await page.locator('#mat-more').isHidden(), 'a wide page shows all Mat apps');
  await page.setViewportSize({ width: 600, height: 900 });
  const visible = () => page.locator('#mat-apps .ti-app:visible').count();
  const more = page.locator('#mat-more');
  if (await more.isVisible()) {
    const last = keys[keys.length - 1];
    check(await visible() < total && await more.innerText() === 'Alle ' + total + ' zeigen', 'the section shows the first apps and says how many there are');
    await page.fill('#picker-search', await app(last).getAttribute('data-name'));
    check(await app(last).isVisible(), 'the search finds a folded one');
    check(await more.isHidden(), 'without the button of the section beside the hits');
    await page.keyboard.press('Escape');
    check(await app(last).isHidden(), 'afterwards it is folded again');
    await more.click();
    check(await visible() === total && await more.getAttribute('aria-expanded') === 'true', 'the button shows all');
    await app(last).click();
    await more.click();
    check(await app(last).isVisible() && await visible() < total, 'folded again, a picked one stays');
    await page.click('#pack-open');
    await page.click('#pack-clear');
    check(await app(last).isHidden(), 'until it is taken out');
  }

  await page.setViewportSize({ width: 1280, height: 900 });

  // the install options: one closed row, only there with a Mat app that asks something
  const setup = page.locator('#mat-setup');
  if (await setup.count() > 0) {
    check(await setup.isHidden(), 'nothing to set up without a Mat app');
    const key = await setup.locator('[data-thix-options]').first().getAttribute('data-thix-options');
    await app(key).click();
    const row = setup.locator('[data-thix-options="' + key + '"]');
    check(await setup.isVisible() && await row.isHidden(), 'the options of a Mat app are there, and closed');
    await setup.locator('> summary').click();
    await row.locator('> summary').click();
    check(await row.locator('input:visible').count() > 0, 'opened they can be changed');
  }

  await context.close();
}

(async () => {
  fs.mkdirSync(shots, { recursive: true });
  const browser = await chromium.launch({ ...__launchTarget('msedge'), headless: true });
  const context = await browser.newContext({ viewport: { width: 1280, height: 860 }, locale: 'de-DE' });
  const page = await context.newPage();
  const errors = [];
  const watch = (p) => {
    p.on('pageerror', (e) => errors.push(e.message));
    p.on('console', (m) => { if (m.type() === 'error' && !/Failed to load resource/.test(m.text())) errors.push(m.text()); });
  };
  watch(page);

  try {
    console.log('Setup / sign-in');
    await page.goto(base + '/');
    if (page.url().includes('/Account/Setup')) {
      await shot(page, 'cloud-setup');
      await page.fill('#UserName', admin.user);
      await page.fill('#DisplayName', admin.name);
      await page.fill('#Password', admin.password);
      await page.fill('#Repeat', admin.password);
      await Promise.all([page.waitForNavigation(), page.click('#setup-form button[type=submit]')]);
      check(new URL(page.url()).pathname === '/', 'the setup assistant creates the administrator and leads to the start page');
    } else {
      await signIn(page, admin);
    }

    // a second account (once)
    await page.goto(base + '/Admin/Users?q=' + person.user);
    if (!(await page.content()).includes('>' + person.name + '<')) {
      await page.goto(base + '/Admin/Users/Edit');
      await page.fill('#UserName', person.user);
      await page.fill('#DisplayName', person.name);
      await page.fill('#Password', person.password);
      await Promise.all([page.waitForNavigation(), page.click('form.mat-form button.mat-btn--primary')]);
    }

    console.log('The start page of a visitor');
    const visitor = await browser.newContext({ viewport: { width: 1280, height: 900 }, locale: 'de-DE', colorScheme: 'light' });
    const anon = await visitor.newPage();
    watch(anon);
    await anon.goto(base + '/?os=windows');
    const box = (p) => p.locator('#paket').getAttribute('data-state');
    const count = (p) => p.locator('#pack-count').innerText();
    check(await anon.locator('.ti-app').count() > 20, 'the catalog lists the apps');
    check(await box(anon) === 'empty' && await count(anon) === 'Klick auf eine App.', 'the package is empty and says what to do');
    await shot(anon, 'cloud-start');
    for (const key of ['firefox', 'vlc', '7zip']) {
      await anon.click('.ti-app[data-key="' + key + '"]');
    }
    await anon.locator('.ti-opt', { hasText: 'Dateiendungen anzeigen' }).click();
    check(await count(anon) === '3 Apps, 1 Einstellung', 'three apps and a setting are in the package');
    check(await anon.innerText('#pack-names') === 'Firefox, VLC media player, 7-Zip, Dateiendungen anzeigen', 'the bar names them in the order of the clicks');
    check(await anon.locator('#pack-list').isHidden(), 'the list of the package is closed');
    await anon.click('#pack-open');
    check(await anon.locator('#pack-pile li:visible').count() === 4, 'opened it shows each of them');
    await anon.screenshot({ path: path.join(shots, 'cloud-start-list.png') });
    await anon.keyboard.press('Escape');
    check(await anon.locator('#pack-list').isHidden(), 'and Escape closes it');

    await anon.evaluate(() => { document.activeElement && document.activeElement.blur(); });
    await anon.keyboard.press('/');
    await anon.keyboard.type('spot');
    check(await anon.locator('.ti-app:visible').count() < 5, 'the search narrows the apps');
    await anon.keyboard.press('Enter');
    check(await anon.isChecked('.ti-app[data-key="spotify"] input'), 'Enter picks the first hit');
    for (const [words, key] of [['7zip', '7zip'], ['vscode', 'vscode'], ['vs code', 'vscode'], ['mail', 'thunderbird'], ['e-mail', 'thunderbird']]) {
      await anon.fill('#picker-search', words);
      check(await anon.locator('.ti-app[data-key="' + key + '"]').isVisible(), 'the search finds ' + key + ' for "' + words + '"');
    }
    await anon.keyboard.press('Escape');
    check(await anon.locator('.ti-app:visible').count() > 20, 'Escape brings all apps back');
    await anon.click('#pack-open');
    await anon.click('#pack-pile button[aria-label^="Spotify"]');
    check(!await anon.isChecked('.ti-app[data-key="spotify"] input') && await count(anon) === '3 Apps, 1 Einstellung', 'a click in the list takes an app out');
    await anon.click('#pack-open');

    const set = anon.locator('.ti-set').first();
    await set.click();
    check(await set.getAttribute('aria-pressed') === 'true' && await anon.isChecked('.ti-app[data-key="keepassxc"] input'), 'a ready-packed set adds what is missing');
    const second = anon.locator('.ti-set').nth(1);
    await second.click();
    await set.click();
    check(await second.getAttribute('aria-pressed') === 'true' && !await anon.isChecked('.ti-app[data-key="keepassxc"] input') && await anon.isChecked('.ti-app[data-key="vlc"] input'),
      'a set switched off leaves the other set and what was picked by hand');
    await second.click();
    check(await count(anon) === '3 Apps, 1 Einstellung', 'and the second one leaves what was there before');
    await anon.waitForTimeout(700);
    await shot(anon, 'cloud-start-picked');
    // the view as a visitor sees it (a full-page picture repeats the sticky bars)
    await anon.evaluate(() => { document.activeElement && document.activeElement.blur(); window.scrollTo(0, 0); });
    await anon.screenshot({ path: path.join(shots, 'cloud-start-view.png') });
    // the download itself is not part of this check: 204 leaves the page as it is
    await anon.route('**/download?platform=*', (route) => route.fulfill({ status: 204 }));
    await anon.click('#pack-go');
    await anon.waitForSelector('#paket[data-state=ready]');
    const link = await anon.inputValue('#pack-link');
    check(/\/b\/[0-9a-f]{32}$/.test(link), 'the result shows the link to pass on');
    const bundleToken = link.split('/').pop();
    const hasProgram = await anon.locator('#done-missing').isHidden();
    check(await anon.innerText('#done-title') === (hasProgram ? 'Dein Paket ist fertig' : 'Dein Paket ist gespeichert'), 'the result says whether there is a download');
    await anon.waitForTimeout(500);
    await anon.screenshot({ path: path.join(shots, 'cloud-start-done.png') });
    check(await anon.locator('#done-inside li').count() === 4, 'and shows what was packed');
    await anon.goto(base + '/b/' + bundleToken);
    const parcel = await anon.innerText('.ti-parcel');
    check(parcel.includes(hasProgram ? 'Für Windows herunterladen' : 'fehlt in dieser Cloud noch'), 'the page of the package offers the Windows download (or says that there is none)');
    check(await anon.locator('.ti-goods li').count() === 4, 'and shows what is in it');
    await shot(anon, 'cloud-bundle');
    await Promise.all([anon.waitForNavigation(), anon.click('.ti-after a')]);
    check(await count(anon) === '3 Apps, 1 Einstellung', 'as a template it opens the start page with the same content');
    await Promise.all([anon.waitForNavigation(), anon.click('[data-os-link=macos]')]);
    check(await anon.isChecked('.ti-app[data-key="firefox"] input') && await count(anon) === '2 Apps, 1 Einstellung', 'the other system keeps what it has');
    check(await anon.innerText('#start-away') === 'Nicht für macOS: 7-Zip.', 'and says what it does not have');
    await Promise.all([anon.waitForNavigation(), anon.click('[data-os-link=windows]')]);
    check(await count(anon) === '3 Apps, 1 Einstellung' && await anon.locator('#start-away').isHidden(), 'back again everything is there');
    await anon.goto(base + '/?os=windows&apps=firefox,no-such-app');
    check(await count(anon) === '1 App', 'an address can bring apps along');
    const bundle = await api('GET', '/api/v1/bundles/' + bundleToken + '?arch=x64');
    check(bundle.status === 200 && bundle.data.packages.length === 3 && bundle.data.scripts.length === 1, 'the program finds the bundle by its token (3 apps, 1 script)');
    await anon.goto(base + '/?os=macos');
    check((await anon.content()).includes('Dock automatisch ausblenden'), 'macOS shows the Mac apps and scripts');
    await shot(anon, 'cloud-start-macos');

    await matApps(browser, watch);
    await keysAndClicks(browser, watch);

    console.log('A device through the API');
    const enroll = await api('POST', '/api/v1/devices/enroll', null, {
      userName: person.user, password: person.password,
      device: { name: 'BUERO-PC-07', os: 'Windows', osVersion: '10.0.26200', architecture: 'X64', agentVersion: 'local-20261116', hardwareId: 'E2E-BUERO-PC-07' },
    });
    check(enroll.status === 200 && enroll.data.device.syncEnabled, 'a device enrolls with name and password and has Sync on');
    const token = enroll.data.token;
    const catalog = await api('GET', '/api/v1/catalog?os=windows&arch=x64', token);
    const firefox = catalog.data.packages.find((p) => p.key === 'firefox');
    const vlc = catalog.data.packages.find((p) => p.key === 'vlc');
    const inventory = await api('PUT', '/api/v1/device/inventory', token, {
      apps: [
        { name: 'Mozilla Firefox (x64 de)', version: '120.0', publisher: 'Mozilla', packageId: firefox.id, source: 'registry' },
        { name: 'VLC media player', version: '3.0.20', publisher: 'VideoLAN', packageId: vlc.id, source: 'registry' },
        { name: 'Microsoft Visual C++ 2022 Redistributable', version: '14.40', publisher: 'Microsoft', source: 'registry' },
      ],
      collectedAt: new Date().toISOString(),
    });
    check(inventory.status === 204, 'the device reports its inventory');

    // the person sends an action from the browser; the device takes it
    // (a person whose password an administrator set chooses their own first: the browser part runs as the administrator, who sees every device)
    const anna = page;
    await anna.goto(base + '/Devices');
    await shot(anna, 'cloud-devices');
    const deviceId = enroll.data.device.id;
    await anna.goto(base + '/Devices/Detail?id=' + deviceId + '&tab=software');
    check((await anna.content()).includes('Mozilla Firefox (x64 de)'), 'the inventory is shown on the tab Software');
    await shot(anna, 'cloud-device-software');
    await anna.goto(base + '/Devices/Push?id=' + deviceId);
    await pick(anna, '#Kind', 'Install');
    await pick(anna, '#PackageId', String(vlc.id));
    await shot(anna, 'cloud-device-push');
    await Promise.all([anna.waitForNavigation(), anna.click('form.mat-form button.mat-btn--primary')]);
    check(anna.url().includes('/Actions/Detail'), 'sending an action leads to the action');
    const open = await api('GET', '/api/v1/device/actions', token);
    check(open.data.actions.length === 1 && open.data.actions[0].title.includes('VLC'), 'the device finds the action');
    const action = open.data.actions[0];
    await api('POST', '/api/v1/device/actions/' + action.id + '/start', token);
    const now = new Date().toISOString();
    await api('POST', '/api/v1/device/actions/' + action.id + '/finish', token, {
      succeeded: true, exitCode: 0, output: 'Download aus dem Cache: VLC 3.0.21 (40 MB), SHA-256 geprüft\nInstallation mit /S\nFertig.', installedVersion: '3.0.21', startedAt: now, finishedAt: now,
    });
    await anna.goto(base + '/Actions/Detail?id=' + action.id);
    check((await anna.content()).includes('Erfolgreich'), 'the finished action shows its state and output');
    await shot(anna, 'cloud-action');
    await anna.goto(base + '/Actions');
    await shot(anna, 'cloud-actions');

    console.log('Administration');
    await page.goto(base + '/Catalog/Packages');
    check(await page.locator('table.mat-table tbody tr').count() > 20, 'the catalog lists the apps');
    await shot(page, 'cloud-packages');
    await page.goto(base + '/Catalog/Packages/Edit?id=' + firefox.id + '&tab=windows');
    await shot(page, 'cloud-package-windows');
    await page.goto(base + '/Catalog/Packages/Edit?id=' + firefox.id + '&tab=versions');
    await shot(page, 'cloud-package-versions');
    await page.goto(base + '/Catalog/Scripts');
    await shot(page, 'cloud-scripts');

    // a profile with two items and its enrollment
    await page.goto(base + '/Profiles?q=B%C3%BCro');
    if (!(await page.content()).includes('>Büro<')) {
      await page.goto(base + '/Profiles/Edit');
      await page.fill('#Name', 'Büro');
      await page.fill('#Description', 'Browser, Office und PDF für alle Büro-Rechner');
      await Promise.all([page.waitForNavigation(), page.click('form.mat-form button.mat-btn--primary')]);
      for (const key of ['p' + firefox.id, 'p' + vlc.id]) {
        await pick(page, '#Item', key);
        await Promise.all([page.waitForNavigation(), page.click('form.mat-form .mat-btn-row button.mat-btn--primary')]);
      }
    } else {
      await page.click('table.mat-table tbody tr a');
      await page.goto(page.url() + '&tab=items');
    }
    check(await page.locator('.mat-itemlist .mat-item').count() >= 2, 'the profile holds its apps');
    await shot(page, 'cloud-profile-items');
    await page.goto(page.url().replace('tab=items', 'tab=enroll'));
    check((await page.content()).includes('--enroll-key'), 'the enrollment tab shows the silent installation');
    await shot(page, 'cloud-profile-enroll');

    await page.goto(base + '/Admin/Cache');
    await shot(page, 'cloud-cache');
    await page.goto(base + '/Admin/Settings?tab=desktop');
    await shot(page, 'cloud-settings-desktop');
    await page.goto(base + '/About');
    await shot(page, 'cloud-about');

    console.log('Dark and phone');
    const dark = await browser.newContext({ viewport: { width: 1280, height: 860 }, locale: 'de-DE', colorScheme: 'dark' });
    const night = await dark.newPage();
    watch(night);
    await night.goto(base + '/?os=windows');
    await night.click('.ti-app[data-key="firefox"]');
    await night.click('.ti-app[data-key="spotify"]');
    await night.waitForTimeout(700);
    await night.evaluate(() => { document.activeElement && document.activeElement.blur(); window.scrollTo(0, 0); });
    await night.screenshot({ path: path.join(shots, 'cloud-start-dark.png') });
    await signIn(night, admin);
    await night.goto(base + '/Devices/Detail?id=' + deviceId);
    await shot(night, 'cloud-device-dark');

    const phone = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true, locale: 'de-DE',
      userAgent: 'Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36' });
    await phone.addInitScript(() => { navigator.share = async data => { window.shared = data; }; });
    const mobile = await phone.newPage();
    watch(mobile);
    let loaded = 0;
    mobile.on('download', () => loaded++);
    await mobile.goto(base + '/?os=windows');
    const overflow = await mobile.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    check(overflow <= 1, 'the start page fits a phone without sideways scrolling');
    check(!await mobile.locator('#pack-bar').isVisible(), 'without a pick there is no bar at the bottom');
    await mobile.tap('.ti-app[data-key="firefox"]');
    check(await mobile.innerText('#pack-count') === '1 App', 'the bar at the bottom counts');
    await mobile.waitForTimeout(700);
    await mobile.screenshot({ path: path.join(shots, 'cloud-phone-start.png') });
    await mobile.tap('#pack-open');
    await mobile.waitForTimeout(500);
    check(await mobile.locator('#pack-pile li').isVisible(), 'and opens the list');
    await mobile.screenshot({ path: path.join(shots, 'cloud-phone-list.png') });
    await mobile.tap('#pack-go');
    await mobile.locator('#paket[data-state="ready"]').waitFor();
    await mobile.waitForTimeout(700);
    await mobile.screenshot({ path: path.join(shots, 'cloud-phone-ready.png') });
    await mobile.tap('#done-send');
    const shared = await mobile.evaluate(() => window.shared);
    check(shared && shared.url === await mobile.inputValue('#pack-link') && loaded === 0, 'a phone sends the link to the computer and downloads nothing');
    await mobile.goto(base + '/b/' + bundleToken);
    await shot(mobile, 'cloud-phone-bundle');
    await signIn(mobile, admin);
    await mobile.goto(base + '/Devices');
    await shot(mobile, 'cloud-phone-devices');

    check(errors.length === 0, 'no script errors' + (errors.length ? ': ' + errors.join(' | ') : ''));
  } catch (e) {
    failures++;
    console.log('  FAIL ' + (e && e.stack || e));
    await shot(page, 'failure');
  } finally {
    await browser.close();
  }

  console.log(failures === 0 ? 'All browser checks passed.' : failures + ' browser check(s) failed.');
  process.exit(failures === 0 ? 0 : 1);
})();

// Never Edge or Chrome on Windows: Playwright gives every launch a fresh profile, and each such start
// counts as a failed Windows sign-in (ten lock the account). There Playwright's own headless shell
// (npx playwright-core install chromium-headless-shell); elsewhere (CI on Linux) the channel stays as it was.
function __launchTarget(channel) {
  if (process.platform !== 'win32') return channel ? { channel } : {};
  const fs = process.getBuiltinModule('fs'), path = process.getBuiltinModule('path');
  const custom = process.env.PLAYWRIGHT_BROWSERS_PATH;
  const root = custom && custom !== '0' ? custom : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}
