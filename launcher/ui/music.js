/* Music played in small pieces. Opened whole, one piece of music takes some 80 MB for as long as it plays; this way it takes about 10,
   and the place where it turns back is still exact to the sample.
   Music(ctx) -> { play({url, volume, start, end, tail}), volume(v), stop(fade), key } */
const Music = ctx => {
  'use strict';
  const RATE = 48000, AHEAD = 5 * RATE, PIECE = RATE / 2, WARM = 40; // WARM: packets an Opus decoder hears before what it says counts
  let now = null;

  // Ogg -> the Opus packets inside, all as views of the one buffer (a packet cut by a page is joined)
  function open(buffer) {
    const b = new Uint8Array(buffer), v = new DataView(buffer), packets = [];
    let total = 0, rest = null;
    for (let p = 0; p + 27 <= b.length && v.getUint32(p) === 0x4f676753;) {
      const n = b[p + 26]; let q = p + 27 + n, size = 0;
      const last = Number(v.getBigInt64(p + 6, true)); if (last > total) total = last;
      for (let i = 0; i < n; i++) {
        size += b[p + 27 + i];
        if (b[p + 27 + i] === 255 && i < n - 1) continue;
        let piece = b.subarray(q, q + size); q += size; size = 0;
        if (rest) { const j = new Uint8Array(rest.length + piece.length); j.set(rest); j.set(piece, rest.length); piece = j; rest = null; }
        if (b[p + 27 + i] === 255) rest = piece; else packets.push(piece);
      }
      p = q;
    }
    const head = packets.shift(), skip = head[10] | head[11] << 8; packets.shift();
    const toc = packets[0][0], cfg = toc >> 3, frame = (cfg >= 16 ? [120, 240, 480, 960][cfg & 3] : cfg >= 12 ? [480, 960][cfg & 1] : [480, 960, 1920, 2880][cfg & 3]) * [1, 2, 2, 0][toc & 3];
    if (!frame) throw new Error('packets of more than two frames');
    return { packets, skip, frame, channels: head[9], total: Math.min(total, packets.length * frame) - skip };
  }

  // One pass over the music, from a sample to another, put on the clock of the sound card
  function pass(song, from, to, zero) {
    const first = Math.max(0, Math.floor((from + song.skip) / song.frame) - WARM);
    let fed = first, heard = first * song.frame - song.skip, placed = from, kept = [], size = 0, closing = false;
    const o = { zero, from, to, done: false };
    function place(all) {
      while (size >= PIECE || all && size) {
        const n = Math.min(PIECE, size), out = ctx.createBuffer(song.channels, n, RATE);
        for (let at = 0; at < n;) {
          const d = kept[0], take = Math.min(d.n - d.at, n - at);
          for (let c = 0; c < song.channels; c++) out.copyToChannel(d.c[c].subarray(d.at, d.at + take), c, at);
          at += take; d.at += take; if (d.at === d.n) kept.shift();
        }
        size -= n;
        if (!song.begun) { // a slow computer: begin later, never in a hurry
          song.begun = true; const late = Math.round((ctx.currentTime + .05) * RATE) - o.zero;
          if (late > 0) { o.zero += late; song.turn += late; }
        }
        const src = ctx.createBufferSource(), when = o.zero + placed - from; placed += n;
        src.buffer = out; src.connect(song.gain); song.sources.add(src); src.onended = () => { src.disconnect(); song.sources.delete(src); };
        src.start(when / RATE);
      }
    }
    const decoder = new AudioDecoder({
      output(a) {
        const n = a.numberOfFrames, lo = Math.max(0, from - heard), hi = Math.min(n, to - heard); heard += n;
        if (hi > lo && song.live) { const c = []; for (let i = 0; i < song.channels; i++) { const x = new Float32Array(n); a.copyTo(x, { planeIndex: i, format: 'f32-planar' }); c.push(x); } kept.push({ c, at: lo, n: hi }); size += hi - lo; place(false); }
        a.close();
      },
      error(e) { console.warn('musica: ' + e.message); o.done = true; }
    });
    decoder.configure({ codec: 'opus', sampleRate: RATE, numberOfChannels: song.channels });
    o.feed = until => { // until: a moment of the clock
      if (closing) return;
      const last = Math.min(song.packets.length, Math.ceil((to + song.skip) / song.frame));
      const want = Math.min(last, Math.ceil((until - o.zero + from + song.skip) / song.frame));
      for (; fed < want; fed++) decoder.decode(new EncodedAudioChunk({ type: 'key', timestamp: Math.round(fed * song.frame * 1e6 / RATE), data: song.packets[fed] }));
      if (fed >= last) { closing = true; decoder.flush().then(() => { if (song.live) place(true); }).catch(() => {}).finally(() => { o.close(); o.done = true; }); }
    };
    o.close = () => { if (decoder.state !== 'closed') decoder.close(); };
    return o;
  }

  function pump(song) {
    const t = Math.round(ctx.currentTime * RATE), P = song.passes;
    // the computer slept, or the page did: go on from here instead of running after what was lost
    if (song.seen && t - song.seen > AHEAD) { const late = t - song.seen; for (const p of P) p.zero += late; song.turn += late; }
    song.seen = t;
    if (song.turn < t + AHEAD) {
      const p = pass(song, song.start, song.tail ? song.total : song.end, song.turn);
      P.push(p); song.turn += song.end - song.start;
    }
    for (const p of P) p.feed(t + AHEAD);
    song.passes = P.filter(p => !p.done);
  }

  function stop(fade = .45) {
    const song = now; now = null;
    if (!song) return;
    song.live = false; clearInterval(song.timer);
    const g = song.gain.gain, t = ctx.currentTime;
    g.cancelScheduledValues(t); g.setValueAtTime(g.value, t); g.linearRampToValueAtTime(.0001, t + fade);
    setTimeout(() => { for (const s of song.sources) try { s.stop(); } catch {} for (const p of song.passes) p.close(); song.gain.disconnect(); song.packets = []; }, fade * 1000 + 80);
  }

  async function play({ url, volume: v, start = 0, end = 0, tail = false }) {
    if (now?.url === url) { volume(v); return; }
    stop(.45);
    const song = now = { url, live: true, volume: v, sources: new Set(), passes: [], gain: ctx.createGain() };
    song.gain.gain.value = .0001; song.gain.connect(ctx.destination);
    try {
      const r = await fetch(url); if (!r.ok) throw new Error('sem a faixa');
      const o = open(await r.arrayBuffer()); if (!song.live) return;
      Object.assign(song, o);
      song.end = end > start ? Math.min(Math.round(end * RATE), song.total) : song.total; song.start = Math.round(start * RATE); song.tail = tail;
      const zero = Math.round((ctx.currentTime + .25) * RATE);
      song.passes.push(pass(song, 0, tail ? song.total : song.end, zero)); song.turn = zero + song.end;
      pump(song); song.timer = setInterval(() => pump(song), 1000);
      const t = ctx.currentTime; song.gain.gain.setValueAtTime(.0001, t + .2); song.gain.gain.linearRampToValueAtTime(song.volume, t + 1.3);
    } catch (e) { console.warn('musica: ' + e.message); if (now === song) now = null; song.gain.disconnect(); }
  }
  function volume(v) {
    const g = now?.gain.gain, t = ctx.currentTime; if (!g || now.volume === v) return;
    now.volume = v; g.cancelScheduledValues(t); g.setValueAtTime(g.value, t); g.linearRampToValueAtTime(v, t + .35);
  }
  return { play, volume, stop, get playing() { return now?.url || ''; } };
};
