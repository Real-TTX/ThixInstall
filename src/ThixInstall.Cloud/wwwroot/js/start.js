/* ThixInstall.Cloud: the start page. The checkboxes of the form are the truth (they are what is posted, also without this script); the script draws the
   box beside them, keeps the order in which things were picked, searches, and sends the form in the background so that the page can show the result.
   - A pick flies into the box, a click on something in the box takes it out. The starter sets add what is missing; switched off again, a set leaves what
     was picked by hand and what another chosen set holds.
   - The first Mat app brings MatLauncher along (the server says which apps these are: data-mat), it leaves with the last one unless it was picked by hand.
     Taken out, it does not come back by itself in this package, also not after a switch of the system ("without" in the address). An empty box is a new package.
   - The entry of the browser's history keeps the package (history.state): Back shows it as it was, with what came along by itself.
   - "/" searches, Enter picks the first hit, Escape clears the search.
   - Windows / macOS: the address takes the keys along (apps, settings). What the other system does not have is named there and comes back with it.
   - While the package is made nothing can be changed; a change after it opens the box again, so that the result always shows what was packed.
   - The main button posts the form (Accept: application/json) and gets the link and the downloads; Windows starts at once, a Mac asks for the chip.
   - A phone or tablet cannot install what it packs: there the package is not downloaded, its link goes to the computer (the share sheet of the phone).
   Styles are set through the DOM only: the policy of the cloud blocks style attributes. */
(() => {
  'use strict';

  const form = document.getElementById('start-form');
  if (!form) { return; }
  const $ = id => document.getElementById(id);
  const all = (selector, root) => [...(root || form).querySelectorAll(selector)];
  const phone = matchMedia($('start-phone').media);
  // an iPad calls itself a Mac; a Windows tablet can install and does not count
  const hand = /Android|iPhone|iPad|iPod/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const system = form.dataset.os === 'macos' ? 'macOS' : 'Windows';
  const icon = name => '<svg class="mat-icon" aria-hidden="true" focusable="false"><use href="#mat-i-' + name + '"></use></svg>';

  const panel = $('paket');
  const pile = $('pack-pile');
  const heap = $('pack-heap');
  const room = $('pack-room');
  const crate = $('pack-crate');
  const search = $('picker-search');
  const go = $('pack-go');

  if (hand) {
    form.classList.add('is-hand');
    go.innerHTML = icon('box') + '<span></span>';
    go.lastChild.textContent = 'Für ' + (system === 'macOS' ? 'Mac' : system) + ' packen';
    $('bar-go').firstElementChild.textContent = 'Packen';
    $('pack-again').textContent = 'Hier laden';
    if (!navigator.share) {
      $('done-send').innerHTML = icon('copy') + '<span>Link kopieren</span>';
      form.querySelector('[data-copy="#pack-link"]').hidden = true; // one button for it is enough
    }
  }

  /* ---- what can be picked ---- */
  const items = new Map(all('[data-item]').map(element => [element.dataset.item, {
    id: element.dataset.item, element, input: element.querySelector('input'), stage: element.querySelector('.ti-stage'), name: element.dataset.name, label: element.querySelector('.ti-app__name, strong').textContent, key: element.dataset.key,
    words: wordsOf(element.dataset.name), starts: [element.dataset.name, element.dataset.find, element.dataset.item[0] === 'p' ? element.dataset.key : ''].flatMap(startsOf),
  }]));
  let picked = [];
  let byHand = new Set(); // picked one by one, not by a set
  let away = []; // picked on the other system, which this one does not have
  let ready = false;
  let packing = false;
  let answer = null;

  /* ---- the companion of the Mat apps ---- */
  const companion = [...items.values()].find(item => item.element.dataset.mat === 'launcher')?.id;
  const cameAlong = form.dataset.companion === 'auto';
  let refused = !!companion && (form.dataset.without || '').toLowerCase().split(',').includes(items.get(companion).key);
  const isMat = id => items.get(id).element.dataset.mat === 'app';
  const wall = $('mat-apps');
  const tidy = () => all('.is-kept').forEach(element => element.classList.remove('is-kept'));
  const setMore = open => { // the section of the Mat apps: all of them or the most important ones
    const label = $('mat-more').querySelector('[data-more]');
    wall.classList.toggle('is-folded', !open);
    $('mat-more').setAttribute('aria-expanded', String(open));
    label.textContent = open ? label.dataset.less : label.dataset.more;
    tidy();
  };

  /* What the search compares: small letters without accents, hyphens and dots do not count. */
  function wordsOf(text) { return (text || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').split(/[^\p{L}\p{N}]+/u).filter(Boolean); }
  function tight(text) { return wordsOf(text).join(''); }
  /** A text from each of its words on, written as one: "Visual Studio Code" is visualstudiocode, studiocode, code. */
  function startsOf(text) { const words = wordsOf(text); return words.map((_, at) => words.slice(at).join('')); }

  /** The tile of an item for another place: without the mark, decoded at once so that it does not flash. */
  function tile(id) {
    const copy = items.get(id).stage.cloneNode(true);
    copy.querySelector('.ti-tick')?.remove();
    const image = copy.querySelector('img');
    if (image) { image.decoding = 'sync'; }
    return copy;
  }

  function words() {
    const apps = picked.filter(id => id[0] === 'p').length;
    const scripts = picked.length - apps;
    return [apps && apps + (apps === 1 ? ' App' : ' Apps'), scripts && scripts + (scripts === 1 ? ' Einstellung' : ' Einstellungen')].filter(Boolean).join(', ');
  }

  function say(text) { $('pack-say').textContent = text; }

  /* ---- the box ---- */
  /** As large as fits: three or four beside each other, smaller ones for a large package; what then still does not fit scrolls. */
  function fit() {
    panel.style.setProperty('--rows', Math.max(1, Math.ceil(picked.length / 4)));
    const width = room.clientWidth;
    const height = room.clientHeight - 18;
    const gap = 10;
    const cell = columns => Math.min(columns === 3 ? 84 : 72, Math.floor((width - gap * (columns - 1)) / columns));
    const columns = picked.length <= 3 ? 3 : 4;
    const w = cell(columns);
    const small = columns === 4 && Math.ceil(picked.length / 4) * (Math.min(64, w) + 45) > height;
    pile.style.setProperty('--c', columns);
    pile.style.setProperty('--w', w + 'px');
    pile.style.setProperty('--s', Math.min(w, small ? 46 : columns === 3 ? 76 : 62) + 'px');
    pile.classList.toggle('is-small', small);
    more();
  }

  /** Fades the edge behind which there is more. */
  function more() {
    heap.classList.toggle('is-long', heap.scrollHeight > heap.clientHeight + 1);
    heap.classList.toggle('is-up', heap.scrollTop < -4);
  }

  const tilt = id => [-2.5, 1.5, -1, 2.5, -1.8, 1, 2][[...id].reduce((sum, c) => sum * 7 + c.charCodeAt(0), 3) % 7];

  function draw() {
    const before = new Map([...pile.children].map(li => [li.dataset.id, li.getBoundingClientRect()]));
    panel.dataset.state = ready ? 'ready' : picked.length ? 'open' : 'empty';
    if (companion) { $('pack-along').hidden = !(picked.includes(companion) && picked.some(isMat)); }
    [...pile.children].forEach(li => { if (!picked.includes(li.dataset.id)) { li.remove(); } });
    const there = new Set([...pile.children].map(li => li.dataset.id));
    picked.filter(id => !there.has(id)).forEach(id => {
      const li = document.createElement('li');
      li.dataset.id = id;
      li.style.setProperty('--r', tilt(id) + 'deg');
      const button = document.createElement('button');
      button.type = 'button';
      button.setAttribute('aria-label', items.get(id).name + ' herausnehmen');
      const stage = tile(id);
      stage.insertAdjacentHTML('beforeend', '<span class="ti-pile__out">' + icon('x') + '</span>');
      const name = document.createElement('span');
      name.className = 'ti-pile__name';
      name.textContent = items.get(id).label; // it says where a long word may break
      button.append(stage, name);
      li.append(button);
      pile.append(li);
    });
    fit();
    // what was in the box moves to its new place
    if (!calm.matches && !ready) {
      [...pile.children].forEach(li => {
        const a = before.get(li.dataset.id);
        if (!a || !a.width) { return; }
        const b = li.getBoundingClientRect();
        if (Math.abs(a.left - b.left) + Math.abs(a.top - b.top) > 1) {
          li.animate([{ transform: `translate(${a.left - b.left}px, ${a.top - b.top}px) scale(${a.width / b.width})`, transformOrigin: '0 0' }, { transform: 'none', transformOrigin: '0 0' }],
            { duration: 300, easing: 'cubic-bezier(.2,.8,.2,1)' });
        }
      });
    }

    const empty = picked.length === 0;
    $('pack-count').textContent = empty ? 'Klick auf eine App.' : words();
    $('bar-count').textContent = empty ? 'Noch leer' : words();
    $('pack-empty').hidden = empty;
    [go, $('bar-go'), $('pack-open')].forEach(button => button.setAttribute('aria-disabled', String(empty)));
    $('pack-stack').replaceChildren(...picked.slice(-7).map(id => { const stage = tile(id); stage.dataset.id = id; return stage; }));
    all('.ti-set').forEach(button => button.setAttribute('aria-pressed', String(button.dataset.set.split(' ').every(id => picked.includes(id)))));
    // the other system starts with the same choice, as far as it has it
    // a companion that came by itself does so again over there; one that is not wanted is named
    const chosen = [...picked.filter(id => id !== companion || byHand.has(id)).map(id => items.get(id)), ...away];
    const without = companion && !picked.includes(companion) && (refused || picked.some(isMat)) ? '&without=' + items.get(companion).key : '';
    const keys = (kind, name) => { const list = chosen.filter(item => item.id[0] === kind && item.key).map(item => encodeURIComponent(item.key)).join(','); return list && '&' + name + '=' + list; };
    all('[data-os-link]').forEach(link => { link.href = '/?os=' + link.dataset.osLink + keys('p', 'apps') + keys('s', 'settings') + without; });
    $('start-away').hidden = !away.length;
    $('start-away').textContent = away.length ? 'Nicht für ' + system + ': ' + away.map(item => item.name).join(', ') + '.' : '';
    keep();
  }

  /* ---- the way back: the entry of the history knows the package, the checkboxes alone do not say what came along or was taken out ---- */
  function keep() {
    try {
      history.replaceState({ ...history.state, pack: { picked, byHand: [...byHand], refused, away: away.map(({ id, key, name }) => ({ id, key, name })) } }, '');
    } catch { /* too often for this browser: the last one counts */ }
  }
  /** Takes the package of this entry; false when there is none, or when somebody came anew (a link to the same address leaves the entry as it is). */
  function restore() {
    const pack = history.state && history.state.pack;
    if (!pack || performance.getEntriesByType('navigation')[0]?.type === 'navigate') { return false; }
    picked = pack.picked.filter(id => items.has(id));
    byHand = new Set(pack.byHand.filter(id => picked.includes(id)));
    ({ refused, away } = pack);
    items.forEach(item => { item.input.checked = picked.includes(item.id); });
    return true;
  }

  /* ---- the other system: the address brings the keys, the names of what is missing here come from the page before ---- */
  const sameKey = (kind, key) => kind + (kind === 's' ? key.replace(/^(win|mac)-/, '') : key); // win-show-extensions and mac-show-extensions are one setting
  function keepNames() {
    const names = [...picked.map(id => items.get(id)), ...away].map(item => [item.id[0] + item.key, item.name]);
    try { sessionStorage.setItem('ti-names', JSON.stringify(Object.fromEntries(names))); } catch { /* then nothing is said about it */ }
  }
  function findAway() {
    const query = new URLSearchParams(location.search);
    const here = new Set([...items.values()].map(item => sameKey(item.id[0], item.key)));
    let names = {};
    try { names = JSON.parse(sessionStorage.getItem('ti-names')) || {}; } catch { /* no names */ }
    away = [['p', 'apps'], ['s', 'settings']].flatMap(([kind, name]) => (query.get(name) || '').split(',')
      .filter(key => typeof names[kind + key] === 'string' && !here.has(sameKey(kind, key))).map(key => ({ id: kind, key, name: names[kind + key] })));
  }

  /**
   * The checkboxes follow; the toolkit shows and hides the install options of the Mat apps on a change of the form. What was clicked (still) stays where it is
   * on the screen, also when a folded row over it opens or closes.
   */
  function tick(still) {
    const top = still && still.getBoundingClientRect().top;
    items.forEach(item => { item.input.checked = picked.includes(item.id); });
    form.dispatchEvent(new Event('change', { bubbles: true }));
    if (still) { [form.closest('.mat-main'), document.scrollingElement].forEach(view => { if (view) { view.scrollTop += still.getBoundingClientRect().top - top; } }); }
  }

  /* ---- into the box and out again: sideways evenly, a little up, then falling ---- */
  const seen = rect => rect && rect.width && rect.bottom > 0 && rect.top < innerHeight;
  const inBox = id => phone.matches ? $('pack-stack').querySelector(`[data-id="${id}"]`) : pile.querySelector(`[data-id="${id}"] .ti-stage`);

  function fly(id, from, to, delay, land) {
    if (calm.matches || document.hidden || !seen(from) || !to || !to.width) { land(); return; }
    const outer = document.createElement('div');
    const inner = document.createElement('div');
    outer.className = 'ti-fly';
    inner.style.setProperty('--s', to.width + 'px');
    inner.style.transformOrigin = '0 0';
    inner.append(tile(id));
    outer.append(inner);
    document.body.append(outer);
    const scale = from.width / to.width;
    const top = Math.min(from.top, to.top) - (phone.matches ? 20 : 46);
    const time = Math.min(620, 380 + Math.abs(to.left - from.left) * .2);
    outer.style.visibility = 'hidden';
    setTimeout(() => { outer.style.visibility = ''; }, delay);
    outer.animate([{ transform: `translateX(${from.left}px)` }, { transform: `translateX(${to.left}px)` }], { duration: time, delay, fill: 'both', easing: 'cubic-bezier(.35,.1,.5,1)' });
    inner.animate([
      { transform: `translateY(${from.top}px) scale(${scale}) rotate(0deg)`, easing: 'cubic-bezier(.2,.7,.4,1)' },
      { transform: `translateY(${top}px) scale(${(scale + 1) / 2}) rotate(-7deg)`, offset: .45, easing: 'cubic-bezier(.6,0,.9,.6)' },
      { transform: `translateY(${to.top}px) scale(1) rotate(0deg)` }], { duration: time, delay, fill: 'both' }).onfinish = () => { outer.remove(); land(); };
  }

  /** set: the box somebody clicked; the tiles that are out of sight fly from there. */
  function add(ids, set) {
    ids = ids.filter(id => items.has(id) && !picked.includes(id));
    if (!ids.length) { return; }
    if (!set) { ids.forEach(id => byHand.add(id)); }
    const along = companion && !refused && ids.some(isMat) && !picked.some(isMat) && !picked.includes(companion) && !ids.includes(companion);
    if (along) { ids.push(companion); }
    const origin = set && set.querySelector('.ti-stage').getBoundingClientRect();
    const from = new Map(ids.map(id => { const rect = items.get(id).stage.getBoundingClientRect(); return [id, seen(rect) ? rect : origin]; }));
    ready = false;
    picked.push(...ids);
    tick(set);
    draw();
    if (!phone.matches) { heap.scrollTop = -heap.scrollHeight; }
    ids.forEach((id, index) => {
      const target = inBox(id);
      if (!target) { return; }
      const holder = phone.matches ? target : target.closest('li');
      const box = target.getBoundingClientRect();
      // the tile leans: its frame is a little larger than itself
      const to = { left: box.left + (box.width - target.offsetWidth) / 2, top: box.top + (box.height - target.offsetHeight) / 2, width: target.offsetWidth };
      holder.style.opacity = '0';
      fly(id, from.get(id), to, index * 55, () => { holder.style.opacity = ''; crate.classList.remove('is-bumped'); void crate.offsetWidth; crate.classList.add('is-bumped'); });
    });
    say(ids.map(id => items.get(id).name).join(', ') + ' im Paket. ' + (along ? $('pack-along').textContent + ' ' : '') + words() + '.');
  }

  /** still: what was clicked on the page, a tile or a set. */
  function take(ids, still) {
    ids = ids.filter(id => picked.includes(id));
    if (!ids.length) { return; }
    if (ids.includes(companion)) {
      refused = true;
    } else if (picked.includes(companion) && !byHand.has(companion) && !picked.some(id => isMat(id) && !ids.includes(id))) {
      ids.push(companion);
    }
    const from = new Map(ids.map(id => [id, inBox(id)?.getBoundingClientRect()]));
    ready = false;
    picked = picked.filter(id => !ids.includes(id));
    ids.forEach(id => byHand.delete(id));
    if (!picked.length) { refused = false; } // empty: a new package
    if (still && still.matches('[data-item]')) { still.classList.add('is-kept'); } // it does not fold away under the pointer
    tick(still);
    draw();
    if (!phone.matches) {
      ids.forEach((id, index) => {
        const stage = items.get(id).stage;
        const to = stage.getBoundingClientRect();
        if (!seen(to)) { return; }
        stage.style.opacity = '0';
        fly(id, from.get(id), to, index * 25, () => { stage.style.opacity = ''; });
      });
    }
    say(ids.map(id => items.get(id).name).join(', ') + ' herausgenommen. ' + (words() || 'Das Paket ist leer') + '.');
  }

  /** A set goes out again: what it brought, not what was picked by hand or belongs to another chosen set (unless nothing else is left to take). */
  function takeSet(button) {
    const ids = button.dataset.set.split(' ');
    const others = all('.ti-set[aria-pressed="true"]').filter(set => set !== button).flatMap(set => set.dataset.set.split(' '));
    const free = ids.filter(id => !others.includes(id));
    const own = free.filter(id => !byHand.has(id));
    take(own.length ? own : free.length ? free : ids, button);
  }

  /* ---- packing: the server makes the package, the lid closes, the download starts ---- */
  function fail(text) {
    $('pack-error').textContent = text;
    $('pack-error').hidden = !text;
    if (text && phone.matches) { sheet(true); }
  }

  /** Out of reach: the page under the sheet of a phone, and while the package is made everything that would change it. */
  function reach() {
    const open = form.classList.contains('is-open');
    $('start-side').inert = open || packing;
    $('pack-bar').inert = open;
    room.inert = $('pack-empty').inert = packing;
    panel.inert = phone.matches && !open;
  }

  async function pack(submitter) {
    const agentOnly = submitter && submitter.id === 'agent-only';
    if (packing) { return; }
    if (!picked.length && !agentOnly && !form.querySelector('#IncludesAgent:checked')) { search.focus(); return; }
    const button = submitter && submitter.classList.contains('ti-go') ? submitter : go;
    const focused = document.activeElement;
    const body = new FormData(form);
    packing = true;
    reach();
    button.setAttribute('aria-busy', 'true');
    fail('');
    try {
      const response = await fetch(agentOnly ? submitter.getAttribute('formaction') : form.getAttribute('action'),
        { method: 'POST', body, signal: AbortSignal.timeout(60000), headers: { Accept: 'application/json' }, credentials: 'same-origin', cache: 'no-store' });
      const isJson = (response.headers.get('content-type') || '').includes('json');
      const result = isJson ? await response.json() : null;
      if (response.ok && result && result.token) {
        answer = result;
        await close(agentOnly);
      } else {
        // 400 without a message: the anti-forgery token no longer fits (signed in or out in another tab)
        fail(result && result.error ? result.error : response.status === 400 ? 'Lade die Seite neu und versuch es noch einmal.' : response.status === 429 ? 'Zu viele Pakete auf einmal. Versuch es in einer Minute noch einmal.' : 'Das hat nicht geklappt. Versuch es noch einmal.');
      }
    } catch {
      fail(navigator.onLine === false ? 'Du bist offline.' : 'Die Cloud antwortet nicht. Versuch es noch einmal.');
    } finally {
      packing = false;
      reach();
      button.removeAttribute('aria-busy');
      if (!ready && document.activeElement === document.body) { focused.focus({ preventScroll: true }); }
    }
  }

  /** Everything sinks into the box, then the lid closes and the panel shows what comes next. */
  async function close(agentOnly) {
    if (!calm.matches && !phone.matches && !document.hidden && !agentOnly) {
      const floor = room.getBoundingClientRect().bottom;
      const sinking = [...pile.children].map((li, index) => li.animate([{ transform: 'none' }, { transform: `translateY(${floor - li.getBoundingClientRect().top + 10}px)` }],
        { duration: 300, delay: Math.min(index * 14, 280), easing: 'cubic-bezier(.6,0,.9,.6)', fill: 'forwards' }));
      await Promise.all(sinking.map(animation => animation.finished.catch(() => null)));
      sinking.forEach(animation => animation.cancel());
    }

    const downloads = answer.downloads || [];
    $('pack-link').value = answer.link;
    $('done-title').textContent = downloads.length ? 'Dein Paket ist fertig' : 'Dein Paket ist gespeichert';
    $('done-sub').hidden = !downloads.length;
    $('done-sub').textContent = hand ? 'Öffne den Link an deinem Rechner.' : downloads.length > 1 ? 'Welcher Chip steckt in deinem Mac?' : 'Der Download läuft.';
    $('done-missing').hidden = downloads.length > 0;
    $('done-steps').hidden = hand || !downloads.length;
    $('done-send').hidden = !hand || !downloads.length;
    $('pack-again').hidden = downloads.length !== 1;
    $('done-chips').hidden = hand || downloads.length < 2;
    $('done-chips').replaceChildren(...(downloads.length < 2 ? [] : downloads.map(download => {
      const link = document.createElement('a');
      link.className = 'ti-go';
      link.href = download.url;
      link.innerHTML = icon('download') + '<span></span>';
      link.lastChild.textContent = download.label;
      link.addEventListener('click', () => { $('done-sub').textContent = 'Der Download läuft.'; say('Der Download läuft.'); });
      return link;
    })));

    const shown = agentOnly ? [] : picked.length > 18 ? picked.slice(0, 17) : picked;
    $('done-inside').replaceChildren(...shown.map(id => {
      const li = document.createElement('li');
      const name = document.createElement('span');
      li.title = name.textContent = items.get(id).name;
      name.className = 'mat-sr-only';
      li.append(tile(id), name);
      return li;
    }));
    if (!agentOnly && shown.length < picked.length) {
      const more = document.createElement('li');
      more.className = 'ti-inside__more';
      more.textContent = '+' + (picked.length - shown.length);
      $('done-inside').append(more);
    }
    $('done-inside').hidden = !shown.length;

    morph(() => { ready = true; draw(); });
    if (phone.matches) { sheet(true); }
    $('done-title').focus({ preventScroll: true });
    say($('done-title').textContent + '. ' + ($('done-sub').hidden ? $('done-missing').textContent : $('done-sub').textContent));
    if (downloads.length === 1 && !hand) { location.assign(downloads[0].url); }
  }

  function morph(change) {
    const a = crate.getBoundingClientRect();
    change();
    const b = crate.getBoundingClientRect();
    if (!calm.matches && a.height && b.height) {
      crate.animate([{ height: a.height + 'px', transform: `translateY(${a.bottom - b.bottom}px)`, overflow: 'hidden' }, { height: b.height + 'px', transform: 'none', overflow: 'hidden' }],
        { duration: 420, easing: 'cubic-bezier(.2,.8,.2,1)' });
    }
  }

  /** Phones: the box as a sheet over the page; the rest is out of reach while it is open. */
  function sheet(open) {
    const isPhone = phone.matches;
    form.classList.toggle('is-open', open && isPhone);
    $('pack-open').setAttribute('aria-expanded', String(open && isPhone));
    reach();
    if (isPhone) {
      fit();
      // the bar is gone while nothing is picked
      (open ? $('pack-shut') : $('pack-open').offsetWidth ? $('pack-open') : $('start-title')).focus({ preventScroll: true });
    }
  }

  function reopen() {
    ready = false;
    draw();
  }

  /** A change of the name or the options: the finished package no longer is what stands on the page. */
  function changed(event) {
    if (ready && event.target !== search && !event.target.closest('[data-item]')) { morph(reopen); }
  }

  /* ---- search ---- */
  let hit = null;
  function filter() {
    const query = search.value.trim();
    const whole = tight(query);
    const parts = query.split(/\s+/).map(tight).filter(Boolean);
    // anywhere in a word of the name, but only at the start of a word in the rest
    const fits = item => whole && parts.every(part => item.words.some(word => word.includes(part)) || item.starts.some(start => start.startsWith(part)));
    items.forEach(item => { item.element.hidden = query !== '' && !fits(item); });
    all('.ti-shelf').forEach(shelf => {
      const left = all('.ti-app:not([hidden])', shelf).length;
      shelf.hidden = !left;
      if (query) { shelf.style.setProperty('--n', Math.max(left, 2)); } else { shelf.style.removeProperty('--n'); }
    });
    const left = [...items.values()].filter(item => !item.element.hidden);
    if ($('start-opts')) { $('start-opts').hidden = !left.some(item => item.id[0] === 's'); }
    form.classList.toggle('is-searching', query !== ''); // without the sets, and nothing is folded away
    $('start-none').hidden = left.length > 0 || !query;
    hit?.element.classList.remove('is-hit');
    hit = query ? left.find(item => tight(item.name).startsWith(whole) || tight(item.key) === whole) || left.find(item => tight(item.name).includes(whole)) || left[0] || null : null;
    hit?.element.classList.add('is-hit');
  }

  function clearSearch() { search.value = ''; filter(); }

  /* ---- events ---- */
  $('start-side').addEventListener('change', event => {
    const item = event.target.closest('[data-item]');
    if (!item) { changed(event); return; }
    if (event.target.checked) { add([item.dataset.item]); } else { take([item.dataset.item], item); }
  });
  $('start-side').addEventListener('input', changed);
  all('.ti-set').forEach(button => button.addEventListener('click', () => {
    if (button.getAttribute('aria-pressed') === 'true') { takeSet(button); } else { add(button.dataset.set.split(' '), button); }
  }));
  all('[data-os-link]').forEach(link => link.addEventListener('click', keepNames));
  $('skip-pack').addEventListener('click', event => {
    event.preventDefault();
    if (!phone.matches) { panel.focus(); } else if (picked.length) { sheet(true); } else { search.focus(); }
  });
  pile.addEventListener('click', event => {
    const li = event.target.closest('li');
    if (!li) { return; }
    const next = li.nextElementSibling || li.previousElementSibling;
    take([li.dataset.id]);
    if (phone.matches && !picked.length) { sheet(false); return; }
    (next ? next.querySelector('button') : go).focus({ preventScroll: true, focusVisible: false });
  });
  $('mat-more')?.addEventListener('click', () => setMore(wall.classList.contains('is-folded')));
  $('pack-empty').addEventListener('click', () => {
    away = [];
    take([...picked]);
    tidy();
    if (phone.matches) { sheet(false); }
  });
  form.addEventListener('submit', event => { event.preventDefault(); pack(event.submitter); });
  $('pack-edit').addEventListener('click', () => { morph(reopen); go.focus({ preventScroll: true }); });
  $('pack-again').addEventListener('click', () => { say('Der Download läuft.'); location.assign(answer.downloads[0].url); });
  $('done-send').addEventListener('click', async () => {
    if (!navigator.share) {
      form.querySelector('[data-copy="#pack-link"]').click();
      const label = $('done-send').lastElementChild;
      label.textContent = 'Kopiert';
      setTimeout(() => { label.textContent = 'Link kopieren'; }, 2000);
      return;
    }
    try { await navigator.share({ title: 'Dein Paket für ' + system, url: answer.link }); } catch { /* closed without a choice: the link stands under it */ }
  });
  $('pack-open').addEventListener('click', () => { if (picked.length) { sheet(true); } });
  [$('pack-shut'), $('pack-scrim')].forEach(element => element.addEventListener('click', () => { if (ready) { reopen(); } sheet(false); }));
  $('pack-more')?.addEventListener('click', () => { if (phone.matches) { sheet(false); } });

  search.addEventListener('input', filter);
  $('start-clear').addEventListener('click', () => { clearSearch(); search.focus(); });
  search.addEventListener('keydown', event => {
    if (event.key === 'Enter') {
      event.preventDefault();
      if (!hit) { return; }
      if (picked.includes(hit.id)) { say(hit.name + ' ist schon im Paket.'); } else { add([hit.id]); }
      search.select();
    } else if (event.key === 'Escape' && search.value) {
      event.preventDefault();
      clearSearch();
    }
  });
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && form.classList.contains('is-open')) { $('pack-shut').click(); return; }
    const on = document.activeElement;
    const typing = on && (on.isContentEditable || on.matches('textarea, select, input:not([type="checkbox"], [type="radio"])'));
    if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey || typing || form.classList.contains('is-open')) { return; }
    event.preventDefault();
    search.focus();
    search.select();
  });

  // the description of an app stands under its name (over it where the window ends) and moves inwards at the edge of the page
  function placeTip(event) {
    const app = event.target.closest('.ti-app');
    const tip = app && app.querySelector('.ti-tip');
    if (!tip || app.contains(event.relatedTarget)) { return; }
    const name = app.querySelector('.ti-app__name');
    const lowest = innerHeight - app.getBoundingClientRect().top - tip.offsetHeight - 2;
    tip.style.setProperty('--drop', Math.min(name.offsetTop + name.offsetHeight + 2, lowest) + 'px');
    tip.classList.toggle('is-up', lowest < name.offsetTop);
    const middle = app.getBoundingClientRect().left + app.offsetWidth / 2;
    const side = $('start-side').getBoundingClientRect();
    const half = tip.offsetWidth / 2 + 8;
    tip.style.setProperty('--shift', Math.max(side.left + half - middle, Math.min(0, side.right - half - middle)) + 'px');
  }
  ['pointerover', 'focusin'].forEach(type => $('start-wall').addEventListener(type, placeTip));

  // in the shell the bar over the apps is see-through until something scrolls under it
  const head = form.querySelector('.ti-head');
  const stick = () => head.classList.toggle('is-stuck', form.getBoundingClientRect().top < head.getBoundingClientRect().top - 2);
  document.addEventListener('scroll', stick, { capture: true, passive: true });
  stick();
  heap.addEventListener('scroll', more, { passive: true });
  addEventListener('resize', fit);
  phone.addEventListener('change', () => { sheet(false); draw(); });

  /* ---- start: the package of this entry of the history, else what the server ticked ---- */
  function read() {
    if (!restore()) {
      picked = [...items.values()].filter(item => item.input.checked).map(item => item.id);
      byHand = new Set(picked);
      if (cameAlong) { byHand.delete(companion); }
      findAway();
    }
    ready = false;
    pile.replaceChildren();
    draw();
    filter();
    reach();
    form.dispatchEvent(new Event('change', { bubbles: true }));
  }
  read();
  // the browser puts its own ticks back after this script ran: the package counts
  addEventListener('pageshow', event => { if (!event.persisted && [...items.values()].some(item => item.input.checked !== picked.includes(item.id))) { read(); } });
})();
