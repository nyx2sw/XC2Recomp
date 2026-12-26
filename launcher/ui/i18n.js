/* The interface is written in Portuguese and translated where it is shown: text put on the page, by any part of the
   launcher or sent by the program, is looked up as it arrives. A dictionary maps a sentence to its translation; {0}, {1}
   stand for whatever changes inside it, and what they hold is looked up too. What has no entry is shown as it is, so
   names, paths and numbers need nothing. data-raw on an element leaves everything inside it alone. */
const I18N = (() => {
  'use strict';
  // Each by its own name. The invisible mark keeps this Italiano apart from the game's text language of the same name.
  const languages = [['pt', 'Português'], ['en', 'English'], ['es', 'Español'], ['fr', 'Français'], ['de', 'Deutsch'], ['it', 'Italiano\u200b'], ['ja', '日本語']];
  const locales = { pt: 'pt-BR', en: 'en-US', es: 'es', fr: 'fr-FR', de: 'de-DE', it: 'it-IT', ja: 'ja-JP' };
  const attributes = ['title', 'aria-label', 'placeholder', 'alt'];
  const start = window.__i18n || { lang: 'pt', dict: {} };
  const kept = new WeakMap(); // node -> what was written on it: { name: [source, shown] }
  const missing = new Set();
  let lang = 'pt', plain = new Map(), forms = [];

  function load(next, dict) {
    lang = locales[next] ? next : 'en';
    plain = new Map();
    forms = [];
    for (const [k, v] of Object.entries(dict || {})) {
      if (!/\{\d\}/.test(k)) { plain.set(k, v); continue; }
      const order = [];
      const re = k.split(/(\{\d\})/).map(p => /^\{\d\}$/.test(p) ? (order.push(p[1]), '(.+?)') : p.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('');
      forms.push([new RegExp('^' + re + '$', 's'), order, v, k.replace(/\{\d\}/g, '').length]);
    }
    forms.sort((a, b) => b[3] - a[3]);
    document.documentElement.lang = locales[lang];
  }

  function look(s) {
    if (plain.has(s)) return plain.get(s);
    for (const [re, order, to] of forms) {
      const m = re.exec(s);
      if (m) return to.replace(/\{(\d)\}/g, (_, d) => piece(m[order.indexOf(d) + 1]));
    }
    return null;
  }
  function piece(s) {
    const t = s.trim();
    const found = look(t);
    if (found !== null) return s.replace(t, () => found);
    for (const mark of [' · ', ' › ', ' — ', ', ']) if (s.includes(mark)) return s.split(mark).map(piece).join(mark);
    return s;
  }
  function t(s) {
    if (lang === 'pt' || !s) return s;
    const whole = s.trim().replace(/\s+/g, ' ');
    const lead = /^[·›—]\s/.test(whole) ? whole.slice(0, 2) : ''; // the rest of a line that began in another element
    const core = whole.slice(lead.length);
    if (!/\p{L}{2}/u.test(core)) return s;
    let found = look(core);
    if (found === null) {
      found = piece(core);
      if (found === core) {
        const letter = core.match(/^(\p{Lu}[\p{Lu}\s·]+)$/u) && look(core[0] + core.slice(1).toLowerCase()); // drawn in capitals
        if (letter) found = letter.toLocaleUpperCase(locales[lang]);
        else { missing.add(core); return s; }
      }
    }
    return s.match(/^\s*/)[0] + lead + found + s.match(/\s*$/)[0];
  }

  const raw = el => !el || !!el.closest?.('[data-raw],script,style,kbd');
  function put(node, name, now, write) {
    let mine = kept.get(node);
    if (!mine) kept.set(node, mine = {});
    const old = mine[name];
    const source = old && old[1] === now ? old[0] : now; // our own text coming back
    const shown = t(source);
    mine[name] = [source, shown];
    if (shown !== now) write(shown);
  }
  function text(node) {
    if (!raw(node.parentElement)) put(node, '#', node.data, v => { node.data = v; });
  }
  function element(el) {
    if (raw(el)) return;
    for (const a of attributes) if (el.hasAttribute(a)) put(el, a, el.getAttribute(a), v => el.setAttribute(a, v));
  }
  function all(from) {
    if (from.nodeType === 3) return text(from);
    if (from.nodeType !== 1) return;
    element(from);
    const walk = document.createTreeWalker(from, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT);
    for (let n = walk.nextNode(); n; n = walk.nextNode()) n.nodeType === 3 ? text(n) : element(n);
  }

  load(start.lang, start.dict);
  // Before the page is painted: these run in the same turn as the change
  new MutationObserver(list => {
    for (const m of list) {
      if (m.type === 'childList') m.addedNodes.forEach(all);
      else if (m.type === 'characterData') text(m.target);
      else element(m.target);
    }
  }).observe(document.documentElement, { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: attributes });

  return {
    languages, t, missing,
    get lang() { return lang; },
    get locale() { return locales[lang]; },
    use(next, dict) { load(next, dict); missing.clear(); all(document.documentElement); }
  };
})();
