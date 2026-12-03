import { bridge, fmtDur, h, haptic, tp, tpv, transport } from '../main.js';
import { W } from '../registry.js';

// DevCheck-style Android hardware and system monitor widget + expandable full-screen sheet.
// Reads native hardware telemetry from MainActivity's DeviceMonitor bridge on Android; in browser preview/demo
// shows a clearly labelled preview snapshot so layouts can be designed without a phone attached.

const TABS = [
  ['dashboard', 'Dashboard'],
  ['hardware', 'Hardware'],
  ['battery', 'Battery'],
  ['network', 'Network'],
  ['sensors', 'Sensors'],
  ['system', 'System'],
];

const HIST_MAX = 30;
const sensorWatchers = new Set();
let cachedGpu = null;

function syncSensorWatch() {
  try {
    if (bridge && typeof bridge.setDeviceSensorsWatch === 'function') {
      bridge.setDeviceSensorsWatch(sensorWatchers.size > 0);
    }
  } catch (_) {}
}

function setWatching(id, on) {
  const before = sensorWatchers.size > 0;
  if (on) sensorWatchers.add(id);
  else sensorWatchers.delete(id);
  const after = sensorWatchers.size > 0;
  if (before !== after) syncSensorWatch();
}

function detectWebGlGpu() {
  if (cachedGpu !== null) return cachedGpu;
  try {
    const canvas = document.createElement('canvas');
    const gl = canvas.getContext('webgl') || canvas.getContext('experimental-webgl');
    if (gl) {
      const ext = gl.getExtension('WEBGL_debug_renderer_info');
      const renderer = ext ? gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
      const vendor = ext ? gl.getParameter(ext.UNMASKED_VENDOR_WEBGL) : gl.getParameter(gl.VENDOR);
      cachedGpu = { renderer: renderer ? String(renderer) : '', vendor: vendor ? String(vendor) : '' };
      return cachedGpu;
    }
  } catch (_) {}
  cachedGpu = { renderer: '', vendor: '' };
  return cachedGpu;
}

function webViewVersion() {
  const m = /Chrome\/(\d+(?:\.\d+){1,3})/.exec(navigator.userAgent || '');
  return m ? m[1] : '';
}

function previewSnapshot() {
  const now = Date.now();
  const phase = (now / 1500) % (Math.PI * 2);
  const cpu = Math.round((24 + Math.sin(phase) * 11) * 10) / 10;
  const c0 = Math.round(900 + Math.sin(phase) * 300);
  const c1 = Math.round(780 + Math.cos(phase) * 260);
  return {
    preview: true,
    ts: now,
    device: {
      model: 'Android Tablet',
      manufacturer: 'PhoneBox',
      brand: 'Android',
      product: 'tablet_demo',
      device: 'demo',
      board: 'demo',
      hardware: 'demo',
      soc: 'Quad-Core Processor',
      androidVersion: '14',
      sdk: 34,
      securityPatch: '2026-01-05',
      buildId: 'DEMO.001',
      kernel: '5.15.104',
      abi: 'arm64-v8a',
      abis: ['arm64-v8a', 'armeabi-v7a'],
      glEsVersion: '3.2',
      uptimeMs: 14_700_000,
      awakeMs: 9_200_000,
      deepSleepMs: 5_500_000,
    },
    cpu: {
      cores: 4,
      onlineCores: 4,
      usagePct: cpu,
      coreUsage: [cpu, Math.max(4, cpu - 6), Math.max(3, cpu - 9), Math.max(2, cpu - 12)],
      freqsMhz: [c0, c1, 600, 416],
      minFreqMhz: 416,
      maxFreqMhz: 1800,
      governor: 'schedutil',
      loadAvg: '0.42  0.38  0.31',
      modelName: 'Quad-Core Processor',
      cacheKb: 512,
      arch: 'aarch64',
    },
    memory: {
      totalMb: 4096,
      usedMb: 1940,
      availMb: 2156,
      usedPct: 47.4,
      lowMemory: false,
      buffersMb: 128,
      cachedMb: 920,
      swapTotalMb: 1024,
      swapUsedMb: 180,
    },
    storage: { totalGb: 64, usedGb: 23.4, freeGb: 40.6, usedPct: 36.6 },
    battery: {
      level: 84,
      status: 'charging',
      health: 'good',
      plugged: true,
      source: 'usb',
      tempC: 29.4,
      voltageMv: 4185,
      technology: 'Li-ion',
      currentMa: 420,
      powerW: 1.76,
      chargeMah: 3360,
    },
    thermal: { status: 'none', zones: [{ name: 'Battery', tempC: 29.4 }, { name: 'CPU', tempC: 36.2 }] },
    display: { widthPx: 1280, heightPx: 800, widthDp: 800, heightDp: 500, density: 1.6, densityDpi: 240, refreshHz: 60, sizeInches: 8.0 },
    network: { connected: true, type: 'wifi', ip: '192.168.1.42', rxKbps: 18.4, txKbps: 4.2, totalRxMb: 214.5, totalTxMb: 48.2 },
    sensors: [
      { name: 'Accelerometer', vendor: 'Bosch', type: 1, typeName: 'Accelerometer', powerMa: 0.25, maxRange: 39.2, values: [0.02, 0.14, 9.79] },
      { name: 'Light Sensor', vendor: 'AMS', type: 5, typeName: 'Light', powerMa: 0.15, maxRange: 10000, values: [240] },
      { name: 'Gravity Sensor', vendor: 'Bosch', type: 9, typeName: 'Gravity', powerMa: 0.25, maxRange: 19.6, values: [0.0, 0.12, 9.81] },
    ],
  };
}

function readSnapshot() {
  if (bridge && typeof bridge.deviceInfo === 'function') {
    try {
      const raw = bridge.deviceInfo();
      if (raw && raw !== '{}') return JSON.parse(raw);
    } catch (_) {}
  }
  return previewSnapshot();
}

function fmtSizeMb(mb) {
  if (mb == null || !Number.isFinite(mb)) return '—';
  return mb >= 1024 ? (mb / 1024).toFixed(2) + ' ' + tp('GB') : Math.round(mb) + ' ' + tp('MB');
}

function fmtRateKbps(kbps) {
  if (kbps == null || !Number.isFinite(kbps)) return '—';
  if (kbps >= 1024) return (kbps / 1024).toFixed(2) + ' MB/s';
  if (kbps >= 10) return Math.round(kbps) + ' KB/s';
  return kbps.toFixed(1) + ' KB/s';
}

function fmtTemp(c) {
  return c == null || !Number.isFinite(c) ? '—' : c.toFixed(1) + ' °C';
}

function pctTone(pct, warnAt, critAt) {
  if (pct == null) return '';
  if (pct >= critAt) return 'crit';
  if (pct >= warnAt) return 'warn';
  return 'ok';
}

function batteryTone(b) {
  if (!b) return '';
  if (b.health === 'overheat' || (b.tempC != null && b.tempC >= 43)) return 'crit';
  if (b.plugged || b.status === 'charging' || b.status === 'full') return 'ok';
  if (b.level <= 15) return 'crit';
  if (b.level <= 30) return 'warn';
  return 'ok';
}

function statusLabel(code) {
  if (code === 'charging') return tp('Charging');
  if (code === 'discharging') return tp('Discharging');
  if (code === 'full') return tp('Full');
  if (code === 'not-charging') return tp('Not charging');
  return tp('Unknown');
}

function healthLabel(code) {
  if (code === 'good') return tp('Good');
  if (code === 'overheat') return tp('Overheat');
  if (code === 'dead') return tp('Dead');
  if (code === 'over-voltage') return tp('Over voltage');
  if (code === 'cold') return tp('Cold');
  return tp('Unknown');
}

function sourceLabel(code) {
  if (code === 'usb') return 'USB';
  if (code === 'ac') return tp('AC');
  if (code === 'wireless') return tp('Wireless');
  return tp('Battery');
}

function netTypeLabel(code) {
  if (code === 'wifi') return 'Wi-Fi';
  if (code === 'cellular') return tp('Cellular');
  if (code === 'ethernet') return tp('Ethernet');
  if (code === 'vpn') return 'VPN';
  if (code === 'other') return tp('Other');
  return tp('Offline');
}

function thermalStatusLabel(code) {
  if (code === 'none') return tp('Normal');
  if (code === 'light') return tp('Warm');
  if (code === 'moderate') return tp('Moderate');
  if (code === 'severe') return tp('Hot');
  if (code === 'critical' || code === 'emergency') return tp('Critical');
  return code || '—';
}

function sensorTypeLabel(name) {
  return name ? tp(name) : tp('Sensor');
}

function sparklineSvg(values, stroke) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('class', 'dm-spark');
  svg.setAttribute('viewBox', '0 0 120 28');
  svg.setAttribute('preserveAspectRatio', 'none');
  if (!values || values.length < 2) return svg;
  const pts = [];
  for (let i = 0; i < values.length; i++) {
    const x = (i / (values.length - 1)) * 120;
    const y = 26 - (Math.max(0, Math.min(100, values[i])) / 100) * 24;
    pts.push(x.toFixed(1) + ',' + y.toFixed(1));
  }
  const area = document.createElementNS(ns, 'polygon');
  area.setAttribute('points', '0,28 ' + pts.join(' ') + ' 120,28');
  area.setAttribute('fill', stroke);
  area.setAttribute('fill-opacity', '0.14');
  const line = document.createElementNS(ns, 'polyline');
  line.setAttribute('points', pts.join(' '));
  line.setAttribute('fill', 'none');
  line.setAttribute('stroke', stroke);
  line.setAttribute('stroke-width', '1.8');
  line.setAttribute('stroke-linejoin', 'round');
  svg.append(area, line);
  return svg;
}

function meterBar(pct, tone) {
  const clamped = Math.max(0, Math.min(100, Number(pct) || 0));
  const fill = h('div', 'dm-fill ' + (tone || ''));
  fill.style.width = clamped.toFixed(1) + '%';
  return h('div', 'dm-bar', fill);
}

function kvGroup(title, rows) {
  const clean = rows.filter((r) => r && r[1] != null && r[1] !== '' && r[1] !== '—');
  if (!clean.length) return null;
  return h('div', 'dm-section',
    h('div', 'dm-sec-title', title),
    h('div', 'dm-kv', clean.map((r) => h('div', 'dm-kv-row',
      h('span', 'dm-k', r[0]),
      h('span', 'dm-v', String(r[1]))
    )))
  );
}

function renderDashboard(snap, cpuHist, ramHist) {
  const cpu = snap.cpu || {};
  const mem = snap.memory || {};
  const stor = snap.storage || {};
  const bat = snap.battery || {};
  const net = snap.network || {};
  const dev = snap.device || {};
  const freqs = Array.isArray(cpu.freqsMhz) ? cpu.freqsMhz : [];
  const coreUsage = Array.isArray(cpu.coreUsage) ? cpu.coreUsage : [];
  const maxFreq = cpu.maxFreqMhz || Math.max.apply(null, freqs.filter((f) => f > 0).concat([1000]));

  const validFreqs = freqs.filter((f) => typeof f === 'number' && f > 0);
  const avgMhz = validFreqs.length ? Math.round(validFreqs.reduce((a, b) => a + b, 0) / validFreqs.length) : null;
  const cpuHeadline = cpu.usagePct != null
    ? Math.round(cpu.usagePct) + '%'
    : (avgMhz != null ? avgMhz + ' MHz' : '—');
  const cpuSub = [
    tpv('{n} cores', { n: cpu.cores || freqs.length || 1 }),
    cpu.minFreqMhz && cpu.maxFreqMhz ? `${cpu.minFreqMhz}–${cpu.maxFreqMhz} MHz` : null,
    cpu.governor || null,
  ].filter(Boolean).join(' · ');

  const coreCells = [];
  const count = Math.max(cpu.cores || 0, freqs.length);
  for (let i = 0; i < count; i++) {
    const f = freqs[i];
    const u = coreUsage[i];
    const ratio = u != null ? u : (f != null && maxFreq > 0 ? (f / maxFreq) * 100 : 0);
    const bar = meterBar(ratio, pctTone(ratio, 70, 90));
    coreCells.push(h('div', 'dm-core',
      h('div', 'dm-core-top',
        h('span', 'dm-core-id', 'CPU ' + i),
        h('span', 'dm-core-val', f != null ? (f + ' MHz') : (u != null ? Math.round(u) + '%' : tp('Offline')))
      ),
      bar
    ));
  }

  const cpuCard = h('div', 'dm-panel',
    h('div', 'dm-panel-head',
      h('div', null, h('div', 'dm-panel-title', tp('CPU')), h('div', 'dm-panel-sub', cpuSub)),
      h('div', 'dm-panel-big ' + pctTone(cpu.usagePct, 70, 90), cpuHeadline)
    ),
    sparklineSvg(cpuHist, '#2dd4bf'),
    coreCells.length ? h('div', 'dm-cores', coreCells) : null
  );

  const memSub = [
    mem.cachedMb != null ? tp('Cached') + ' ' + fmtSizeMb(mem.cachedMb) : null,
    mem.swapTotalMb ? tp('Swap') + ' ' + fmtSizeMb(mem.swapUsedMb || 0) + '/' + fmtSizeMb(mem.swapTotalMb) : null,
  ].filter(Boolean).join(' · ');

  const memStorCard = h('div', 'dm-panel',
    h('div', 'dm-panel-head',
      h('div', 'dm-panel-title', tp('Memory')),
      h('div', 'dm-panel-val', `${fmtSizeMb(mem.usedMb)} / ${fmtSizeMb(mem.totalMb)} (${Math.round(mem.usedPct || 0)}%)`)
    ),
    meterBar(mem.usedPct, pctTone(mem.usedPct, 75, 90)),
    sparklineSvg(ramHist, '#38bdf8'),
    memSub ? h('div', 'dm-panel-sub', memSub) : null,
    h('div', 'dm-panel-head dm-gap-top',
      h('div', 'dm-panel-title', tp('Storage')),
      h('div', 'dm-panel-val', stor.totalGb != null
        ? `${stor.usedGb} / ${stor.totalGb} ${tp('GB')} (${Math.round(stor.usedPct || 0)}%)`
        : '—')
    ),
    meterBar(stor.usedPct, pctTone(stor.usedPct, 80, 92))
  );

  const signedCurrent = bat.currentMa != null
    ? (bat.status === 'charging' ? '+' + Math.round(Math.abs(bat.currentMa))
      : bat.status === 'discharging' ? '-' + Math.round(Math.abs(bat.currentMa))
      : String(Math.round(bat.currentMa))) + ' mA'
    : null;
  const batMeta = [
    statusLabel(bat.status),
    bat.plugged ? sourceLabel(bat.source) : null,
    bat.voltageMv != null ? (bat.voltageMv / 1000).toFixed(2) + ' V' : null,
    signedCurrent,
  ].filter(Boolean).join(' · ');

  const linkRoute = transport ? transport() : '';
  const netDisplay = net.connected
    ? netTypeLabel(net.type) + (net.ip ? ' · ' + net.ip : '')
    : (linkRoute === 'usb' ? 'USB (PhoneBox)' : netTypeLabel(net.type));

  const disp = snap.display || {};
  const gpu = detectWebGlGpu();
  const sensorCount = Array.isArray(snap.sensors) ? snap.sensors.length : 0;
  const quickHwCard = h('div', 'dm-panel',
    h('div', 'dm-panel-head',
      h('div', 'dm-panel-title', tp('Hardware')),
      h('div', 'dm-panel-val', dev.soc || dev.hardware || '—')
    ),
    h('div', 'dm-stats-row',
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Graphics')),
        h('b', 'dm-v', gpu.renderer || (dev.glEsVersion ? 'GLES ' + dev.glEsVersion : '—'))
      ),
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Display')),
        h('b', 'dm-v', disp.widthPx && disp.heightPx ? `${disp.widthPx}×${disp.heightPx} · ${disp.refreshHz || 60} Hz` : '—')
      ),
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Sensors')),
        h('b', 'dm-v', tpv('{n} hardware sensors', { n: sensorCount }))
      )
    )
  );

  const batNetCard = h('div', 'dm-panel',
    h('div', 'dm-panel-head',
      h('div', 'dm-panel-title', tp('Battery')),
      h('div', 'dm-panel-big ' + batteryTone(bat), (bat.level >= 0 ? bat.level + '%' : '—') + (bat.tempC != null ? ' · ' + fmtTemp(bat.tempC) : ''))
    ),
    meterBar(bat.level >= 0 ? bat.level : 0, batteryTone(bat)),
    h('div', 'dm-panel-sub', batMeta || '—'),
    h('div', 'dm-stats-row dm-gap-top',
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Network')),
        h('b', 'dm-v', netDisplay)
      ),
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Traffic')),
        h('b', 'dm-v', '↓ ' + fmtRateKbps(net.rxKbps) + ' · ↑ ' + fmtRateKbps(net.txKbps))
      ),
      h('div', 'dm-mini-stat',
        h('span', 'dm-k', tp('Uptime')),
        h('b', 'dm-v', dev.uptimeMs != null ? fmtDur(dev.uptimeMs) : '—')
      )
    )
  );

  return h('div', 'dm-dash', h('div', 'dm-dash-col', cpuCard, quickHwCard), h('div', 'dm-dash-col', memStorCard, batNetCard));
}

function renderHardware(snap) {
  const dev = snap.device || {};
  const cpu = snap.cpu || {};
  const mem = snap.memory || {};
  const stor = snap.storage || {};
  const disp = snap.display || {};
  const gpu = detectWebGlGpu();

  const cpuSection = kvGroup(tp('Processor'), [
    [tp('SoC / Hardware'), dev.soc || dev.hardware],
    [tp('CPU model'), cpu.modelName],
    [tp('Architecture'), [cpu.arch, dev.abi].filter(Boolean).join(' · ')],
    [tp('Cores'), cpu.onlineCores != null && cpu.cores != null ? `${cpu.onlineCores} / ${cpu.cores}` : cpu.cores],
    [tp('Clock range'), cpu.minFreqMhz && cpu.maxFreqMhz ? `${cpu.minFreqMhz}–${cpu.maxFreqMhz} MHz` : null],
    [tp('Governor'), cpu.governor],
    [tp('Cache'), cpu.cacheKb != null ? cpu.cacheKb + ' KB' : null],
    [tp('Load average'), cpu.loadAvg],
  ]);

  const gpuSection = kvGroup(tp('Graphics'), [
    [tp('GPU renderer'), gpu.renderer],
    [tp('GPU vendor'), gpu.vendor],
    ['OpenGL ES', dev.glEsVersion],
  ]);

  const displaySection = kvGroup(tp('Display'), [
    [tp('Resolution'), disp.widthPx && disp.heightPx ? `${disp.widthPx} × ${disp.heightPx} px` : null],
    [tp('Logical size'), disp.widthDp && disp.heightDp ? `${disp.widthDp} × ${disp.heightDp} dp` : null],
    [tp('Density'), disp.densityDpi ? `${disp.densityDpi} dpi (${disp.density}×)` : null],
    [tp('Refresh rate'), disp.refreshHz ? `${disp.refreshHz} Hz` : null],
    [tp('Screen size'), disp.sizeInches ? `${disp.sizeInches}"` : null],
  ]);

  const memSection = kvGroup(tp('Memory & storage'), [
    [tp('Total RAM'), fmtSizeMb(mem.totalMb)],
    [tp('Used RAM'), mem.usedMb != null ? `${fmtSizeMb(mem.usedMb)} (${Math.round(mem.usedPct || 0)}%)` : null],
    [tp('Available RAM'), fmtSizeMb(mem.availMb)],
    [tp('Buffers / Cached'), mem.buffersMb != null || mem.cachedMb != null
      ? `${fmtSizeMb(mem.buffersMb)} / ${fmtSizeMb(mem.cachedMb)}` : null],
    [tp('Swap'), mem.swapTotalMb ? `${fmtSizeMb(mem.swapUsedMb || 0)} / ${fmtSizeMb(mem.swapTotalMb)}` : null],
    [tp('Internal storage'), stor.totalGb != null ? `${stor.usedGb} / ${stor.totalGb} ${tp('GB')} (${stor.freeGb} ${tp('GB')} ${tp('free')})` : null],
  ]);

  return h('div', 'dm-grid2', cpuSection, gpuSection, displaySection, memSection);
}

function renderBattery(snap) {
  const bat = snap.battery || {};
  const therm = snap.thermal || {};
  const tone = batteryTone(bat);
  const hero = h('div', 'dm-panel dm-bat-hero',
    h('div', 'dm-panel-head',
      h('div', null,
        h('div', 'dm-panel-title', tp('Battery')),
        h('div', 'dm-panel-sub', [statusLabel(bat.status), sourceLabel(bat.source), healthLabel(bat.health)].join(' · '))
      ),
      h('div', 'dm-panel-big ' + tone, bat.level >= 0 ? bat.level + '%' : '—')
    ),
    meterBar(bat.level >= 0 ? bat.level : 0, tone)
  );

  const details = kvGroup(tp('Battery details'), [
    [tp('Status'), statusLabel(bat.status)],
    [tp('Power source'), sourceLabel(bat.source)],
    [tp('Health'), healthLabel(bat.health)],
    [tp('Temperature'), fmtTemp(bat.tempC)],
    [tp('Voltage'), bat.voltageMv != null ? `${(bat.voltageMv / 1000).toFixed(3)} V (${bat.voltageMv} mV)` : null],
    [tp('Current'), bat.currentMa != null
      ? (bat.status === 'charging' ? '+' + Math.abs(bat.currentMa) : bat.status === 'discharging' ? '-' + Math.abs(bat.currentMa) : bat.currentMa) + ' mA'
      : null],
    [tp('Power'), bat.powerW != null ? `${bat.powerW} W` : null],
    [tp('Charge counter'), bat.chargeMah != null ? `${bat.chargeMah} mAh` : null],
    [tp('Technology'), bat.technology],
  ]);

  const zoneRows = [];
  if (therm.status) zoneRows.push([tp('Thermal status'), thermalStatusLabel(therm.status)]);
  const zones = Array.isArray(therm.zones) ? therm.zones : [];
  for (let i = 0; i < zones.length; i++) {
    const z = zones[i];
    if (z && z.tempC != null) zoneRows.push([z.name === 'Battery' ? tp('Battery') : z.name, fmtTemp(z.tempC)]);
  }
  const thermalSection = kvGroup(tp('Thermal'), zoneRows);

  return h('div', 'dm-stack', hero, h('div', 'dm-grid2', details, thermalSection));
}

function renderNetwork(snap) {
  const net = snap.network || {};
  const linkRoute = transport ? transport() : '';
  const linkLabel = linkRoute === 'usb' ? 'USB' : linkRoute === 'wifi' ? 'Wi-Fi' : tp('Offline');
  const main = kvGroup(tp('Connection'), [
    [tp('Status'), net.connected ? tp('Connected') : tp('Disconnected')],
    [tp('Type'), netTypeLabel(net.type)],
    [tp('PhoneBox link'), linkLabel],
    [tp('Local IP'), net.ip || '—'],
  ]);
  const traffic = kvGroup(tp('Data transfer'), [
    [tp('Download speed'), fmtRateKbps(net.rxKbps)],
    [tp('Upload speed'), fmtRateKbps(net.txKbps)],
    [tp('Total received'), net.totalRxMb != null ? fmtSizeMb(net.totalRxMb) : null],
    [tp('Total sent'), net.totalTxMb != null ? fmtSizeMb(net.totalTxMb) : null],
  ]);
  return h('div', 'dm-grid2', main, traffic);
}

function renderSensors(snap) {
  const list = Array.isArray(snap.sensors) ? snap.sensors : [];
  if (!list.length) return h('div', 'empty', tp('No sensors reported'));
  return h('div', 'dm-stack',
    h('div', 'dm-panel-sub', tpv('{n} hardware sensors', { n: list.length })),
    h('div', 'dm-sensors', list.map((s) => {
      const vals = Array.isArray(s.values) && s.values.length
        ? s.values.map((v) => Number(v).toFixed(2)).join('  ·  ')
        : null;
      return h('div', 'dm-sensor',
        h('div', 'dm-sensor-head',
          h('b', 'dm-sensor-name', s.name || tp('Sensor')),
          h('span', 'dm-badge', sensorTypeLabel(s.typeName))
        ),
        h('div', 'dm-sensor-meta', [
          s.vendor || null,
          s.maxRange != null ? tp('Range') + ' ' + s.maxRange : null,
          s.powerMa != null ? s.powerMa + ' mA' : null,
        ].filter(Boolean).join(' · ')),
        vals ? h('div', 'dm-sensor-live', vals) : null
      );
    }))
  );
}

function renderSystem(snap) {
  const dev = snap.device || {};
  const abis = Array.isArray(dev.abis) ? dev.abis.join(', ') : dev.abi;
  let appVer = '';
  try { if (bridge && typeof bridge.version === 'function') appVer = bridge.version(); } catch (_) {}
  const wv = webViewVersion();

  const deviceSec = kvGroup(tp('Device'), [
    [tp('Model'), dev.model],
    [tp('Manufacturer'), dev.manufacturer],
    [tp('Brand'), dev.brand],
    [tp('Product'), dev.product],
    [tp('Board'), dev.board],
    [tp('Hardware'), dev.hardware],
  ]);
  const osSec = kvGroup(tp('System'), [
    ['Android', dev.androidVersion ? `${dev.androidVersion} (API ${dev.sdk})` : null],
    [tp('Security patch'), dev.securityPatch],
    [tp('Build'), dev.buildId],
    [tp('Kernel'), dev.kernel],
    ['ABI', abis],
  ]);
  const rtSec = kvGroup(tp('Runtime'), [
    [tp('Uptime'), dev.uptimeMs != null ? fmtDur(dev.uptimeMs) : null],
    [tp('Awake'), dev.awakeMs != null ? fmtDur(dev.awakeMs) : null],
    [tp('Deep sleep'), dev.deepSleepMs != null ? fmtDur(dev.deepSleepMs) : null],
    ['PhoneBox', appVer],
    ['WebView', wv],
  ]);
  return h('div', 'dm-grid2', deviceSec, osSec, rtSec);
}

function renderTabBody(tab, snap, cpuHist, ramHist) {
  if (tab === 'hardware') return renderHardware(snap);
  if (tab === 'battery') return renderBattery(snap);
  if (tab === 'network') return renderNetwork(snap);
  if (tab === 'sensors') return renderSensors(snap);
  if (tab === 'system') return renderSystem(snap);
  return renderDashboard(snap, cpuHist, ramHist);
}

function openDetailModal(initialTab, titleOverride, intervalMs, cpuHist, ramHist) {
  const existing = document.querySelector('.dm-backdrop');
  if (existing) existing.click();

  const watchId = 'modal-' + Date.now() + '-' + Math.random();
  let activeTab = TABS.some((item) => item[0] === initialTab) ? initialTab : 'dashboard';
  let timer = null;

  const backdrop = h('div', 'session-backdrop dm-backdrop');
  const modal = h('div', 'dm-modal');
  modal.setAttribute('role', 'dialog');
  modal.setAttribute('aria-modal', 'true');

  const titleEl = h('b', 'dm-m-title');
  const subEl = h('small', 'dm-m-sub');
  const closeBtn = h('button', 'dm-icon-btn', '✕');
  closeBtn.type = 'button';
  closeBtn.setAttribute('aria-label', tp('Close'));

  const tabBar = h('div', 'dm-tabs');
  const body = h('div', 'dm-body');

  const tabButtons = new Map();
  for (let i = 0; i < TABS.length; i++) {
    const id = TABS[i][0];
    const label = TABS[i][1];
    const btn = h('button', 'dm-tab', tp(label));
    btn.type = 'button';
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      haptic();
      activeTab = id;
      setWatching(watchId, activeTab === 'sensors');
      paint(readSnapshot());
    });
    tabButtons.set(id, btn);
    tabBar.append(btn);
  }

  function paint(snap) {
    const dev = snap.device || {};
    const bat = snap.battery || {};
    const deviceLabel = [dev.manufacturer, dev.model].filter(Boolean).join(' ') || tp('Device monitor');
    titleEl.textContent = titleOverride || deviceLabel;
    subEl.textContent = [
      dev.androidVersion ? 'Android ' + dev.androidVersion : null,
      bat.level >= 0 ? bat.level + '%' : null,
      bat.tempC != null ? fmtTemp(bat.tempC) : null,
      snap.preview ? tp('Preview') : null,
    ].filter(Boolean).join(' · ');

    tabButtons.forEach((btn, id) => btn.classList.toggle('on', id === activeTab));
    body.replaceChildren(renderTabBody(activeTab, snap, cpuHist, ramHist));
  }

  function dismiss() {
    if (timer) { clearInterval(timer); timer = null; }
    setWatching(watchId, false);
    backdrop.remove();
  }

  backdrop.addEventListener('click', (e) => { if (e.target === backdrop) dismiss(); });
  closeBtn.addEventListener('click', (e) => { e.stopPropagation(); haptic(); dismiss(); });
  modal.addEventListener('click', (e) => e.stopPropagation());

  modal.append(
    h('div', 'dm-m-head', h('div', 'dm-m-titles', titleEl, subEl), closeBtn),
    tabBar,
    body
  );
  backdrop.append(modal);
  document.body.append(backdrop);

  setWatching(watchId, activeTab === 'sensors');
  paint(readSnapshot());
  timer = setInterval(() => {
    if (!document.body.contains(backdrop)) { dismiss(); return; }
    const s = readSnapshot();
    if (s.cpu && s.cpu.usagePct != null) { cpuHist.push(s.cpu.usagePct); if (cpuHist.length > HIST_MAX) cpuHist.shift(); }
    if (s.memory && s.memory.usedPct != null) { ramHist.push(s.memory.usedPct); if (ramHist.length > HIST_MAX) ramHist.shift(); }
    paint(s);
  }, Math.max(1000, intervalMs || 2000));
}

W['device-monitor'] = {
  needs: ['tick'],
  create(box, { w, h: rows, o }) {
    const compact = w < 5 || rows < 3;
    const fullPage = w >= 11 && rows >= 5;
    const intervalMs = Math.max(1, Math.min(30, Number(o && o.interval) || 2)) * 1000;
    const titleOverride = o && typeof o.title === 'string' ? o.title.trim() : '';
    const watchId = 'widget-' + Date.now() + '-' + Math.random();

    let activeTab = TABS.some((item) => item[0] === (o && o.tab)) ? o.tab : 'dashboard';
    let lastTick = 0;
    let lastSnap = null;
    let destroyed = false;
    let primeTimer = null;
    const cpuHist = [];
    const ramHist = [];

    box.classList.add('w-device-monitor');
    if (compact) box.classList.add('dm-compact');

    const titleEl = h('span', 'dm-title-text');
    const pillsEl = h('div', 'dm-pills');
    const expandBtn = !fullPage ? h('button', 'dm-icon-btn', '⤢') : null;
    if (expandBtn) {
      expandBtn.type = 'button';
      expandBtn.setAttribute('aria-label', tp('Expand'));
      expandBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        haptic();
        openDetailModal(activeTab, titleOverride, intervalMs, cpuHist, ramHist);
      });
    }

    const head = h('div', 'dm-head', titleEl, pillsEl, expandBtn);
    const body = h('div', 'dm-body');
    const tabButtons = new Map();
    let tabBar = null;

    if (!compact) {
      tabBar = h('div', 'dm-tabs');
      for (let i = 0; i < TABS.length; i++) {
        const id = TABS[i][0];
        const label = TABS[i][1];
        const btn = h('button', 'dm-tab', tp(label));
        btn.type = 'button';
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          haptic();
          activeTab = id;
          setWatching(watchId, activeTab === 'sensors');
          if (lastSnap) paint(lastSnap);
        });
        tabButtons.set(id, btn);
        tabBar.append(btn);
      }
      box.append(head, tabBar, body);
    } else {
      box.append(head, body);
      box.addEventListener('click', () => {
        haptic();
        openDetailModal(activeTab, titleOverride, intervalMs, cpuHist, ramHist);
      });
    }

    function paintCompact(snap) {
      const cpu = snap.cpu || {};
      const mem = snap.memory || {};
      const stor = snap.storage || {};
      const bat = snap.battery || {};
      const freqs = Array.isArray(cpu.freqsMhz) ? cpu.freqsMhz.filter((f) => f > 0) : [];
      const avgMhz = freqs.length ? Math.round(freqs.reduce((a, b) => a + b, 0) / freqs.length) : null;
      const cpuVal = cpu.usagePct != null ? Math.round(cpu.usagePct) + '%' : (avgMhz != null ? avgMhz + ' MHz' : '—');
      const cpuSub = avgMhz != null && cpu.usagePct != null ? avgMhz + ' MHz' : (cpu.governor || '');

      const kpi = (label, val, sub, tone) => h('div', 'dm-kpi',
        h('div', 'dm-k', label),
        h('div', 'dm-kpi-v ' + (tone || ''), val),
        sub ? h('div', 'dm-kpi-s', sub) : null
      );

      body.replaceChildren(
        h('div', 'dm-kpi-grid',
          kpi(tp('CPU'), cpuVal, cpuSub, pctTone(cpu.usagePct, 70, 90)),
          kpi(tp('Memory'), mem.usedPct != null ? Math.round(mem.usedPct) + '%' : '—', fmtSizeMb(mem.usedMb), pctTone(mem.usedPct, 75, 90)),
          kpi(tp('Battery'), bat.level >= 0 ? bat.level + '%' : '—', bat.tempC != null ? fmtTemp(bat.tempC) : statusLabel(bat.status), batteryTone(bat)),
          kpi(tp('Storage'), stor.usedPct != null ? Math.round(stor.usedPct) + '%' : '—', stor.freeGb != null ? stor.freeGb + ' ' + tp('GB') + ' ' + tp('free') : '', pctTone(stor.usedPct, 80, 92))
        )
      );
    }

    function paint(snap) {
      const dev = snap.device || {};
      const bat = snap.battery || {};
      const modelLabel = [dev.manufacturer, dev.model].filter(Boolean).join(' ') || tp('Device monitor');
      titleEl.textContent = titleOverride || modelLabel;

      const pills = [];
      if (snap.preview) pills.push(h('span', 'dm-pill', tp('Preview')));
      if (!compact && dev.androidVersion) pills.push(h('span', 'dm-pill', 'Android ' + dev.androidVersion));
      if (bat.tempC != null) pills.push(h('span', 'dm-pill', fmtTemp(bat.tempC)));
      if (!compact && bat.level >= 0) pills.push(h('span', 'dm-pill ' + batteryTone(bat), bat.level + '%'));
      pillsEl.replaceChildren(...pills);

      if (compact) {
        paintCompact(snap);
      } else {
        tabButtons.forEach((btn, id) => btn.classList.toggle('on', id === activeTab));
        body.replaceChildren(renderTabBody(activeTab, snap, cpuHist, ramHist));
      }
    }

    function refresh(force) {
      if (destroyed) return;
      const now = Date.now();
      if (!force && now - lastTick < intervalMs) return;
      lastTick = now;
      const snap = readSnapshot();
      lastSnap = snap;
      if (snap.cpu && snap.cpu.usagePct != null) {
        cpuHist.push(snap.cpu.usagePct);
        if (cpuHist.length > HIST_MAX) cpuHist.shift();
      }
      if (snap.memory && snap.memory.usedPct != null) {
        ramHist.push(snap.memory.usedPct);
        if (ramHist.length > HIST_MAX) ramHist.shift();
      }
      paint(snap);
      if (force && !snap.preview && snap.cpu && snap.cpu.usagePct == null && !primeTimer) {
        primeTimer = setTimeout(() => { primeTimer = null; refresh(true); }, 350);
      }
    }

    if (!compact && activeTab === 'sensors') setWatching(watchId, true);
    refresh(true);

    return {
      update() { refresh(false); },
      destroy() {
        destroyed = true;
        if (primeTimer) { clearTimeout(primeTimer); primeTimer = null; }
        setWatching(watchId, false);
      },
    };
  },
};
