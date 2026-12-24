#!/usr/bin/env node
// verify.mjs —— 一键自动化验证（v1：启动 / 几何 / 页面高度 / 切页时序 / 设置往返）
//
// 用法:
//   node .tools/verify.mjs [--only=startup,geometry] [--keep] [--json]
//
// 前置: 先构建 `node .tools/dev.mjs build`（或 `dotnet build Island.csproj -c Release`）。
// 约定:
//   - 只断数值/时序，不断像素；不做 UI 点击、不测托盘。
//   - 每个 case 独立 ISLAND_INSTANCE_SUFFIX + ISLAND_SETTINGS_DIR（临时目录），串行执行。
//   - 失败也保留证据：shots/verify/<yyyyMMdd-HHmmss>/<case>/。
//   - 结束后校验真实 %LOCALAPPDATA%\WindowsIsland\settings.json 未被改动（mtime + sha256）。
//
// 注意: 本脚本启动的是 bin\Release\net10.0-windows\Island.exe，日志在 exe 同目录
//       （`Log.cs` 用 AppContext.BaseDirectory，不是 %LOCALAPPDATA%）。

import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawnSync } from 'node:child_process';

const ROOT = path.resolve(import.meta.dirname, '..');
const BUILD_DIR = path.join(ROOT, 'bin', 'Release', 'net10.0-windows');
const EXE = path.join(BUILD_DIR, 'Island.exe');
const LOG = path.join(BUILD_DIR, 'island.log');
const LAUNCH = path.join(ROOT, '.tools', 'launch.mjs');
const SHOT = path.join(ROOT, '.tools', 'bin', 'Shot.dll');
const MOCK_IDLE = path.join(ROOT, 'tests', 'fixtures', 'idle.json');
const REAL_SETTINGS = path.join(
  process.env.LOCALAPPDATA || path.join(ROOT, '.run'),
  'WindowsIsland',
  'settings.json'
);

// ---- 与 C# 端保持一致的几何常量（改 Theme/PerfPage 时同步这里） ----
const SHADOW_PAD = 24;
const TAB_TOP_PAD = 10;
const TAB_ROW_H = 26;
const TAB_GAP = 11;
const BOTTOM_PAD = 14;
const ROW_H = 74;
const PERF_CONTENT_H = 364; // PerfPage.ContentHeight
const PANEL_CHROME = TAB_TOP_PAD + TAB_ROW_H + TAB_GAP + BOTTOM_PAD; // 61
const WINDOW_EXTRA = SHADOW_PAD * 2 + 8;

// 切页后「高度请求」的允许间隔（ms）。反向验证：临时改成 0，tab_timing 必须 FAIL。
const TAB_GAP_MAX_MS = 20;

const CASE_TIMEOUT_MS = 20000;
const CASE_IDS = ['startup', 'geometry', 'perf_page', 'tab_timing', 'settings_roundtrip'];

const ARGS = parseArgs(process.argv.slice(2));

// ===================== 小工具 =====================

function parseArgs(argv) {
  const out = { only: null, keep: false, json: false };
  for (const a of argv) {
    if (a === '--keep') out.keep = true;
    else if (a === '--json') out.json = true;
    else if (a.startsWith('--only=')) {
      out.only = a
        .slice('--only='.length)
        .split(',')
        .map((s) => s.trim())
        .filter(Boolean);
    } else {
      usage('未知参数: ' + a);
    }
  }
  if (out.only) {
    const bad = out.only.filter((id) => !CASE_IDS.includes(id));
    if (bad.length) usage('未知 case: ' + bad.join(','));
  }
  return out;
}

function usage(msg) {
  if (msg) console.error('verify: ' + msg);
  console.error('用法: node .tools/verify.mjs [--only=startup,geometry] [--keep] [--json]');
  console.error('case: ' + CASE_IDS.join(', '));
  process.exit(2);
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/**
 * 运行子进程并把 stdout/stderr 落到临时文件（而不是管道）再读回。
 * 受限环境（沙箱 / 某些 CI runner）会拒绝 Node 的管道型 child_process（spawn EPERM），
 * 文件重定向则不受影响；对普通桌面环境行为不变。
 */
function capture(cmd, args, opts = {}) {
  const tmpBase = path.join(ROOT, '.tools', 'obj');
  fs.mkdirSync(tmpBase, { recursive: true });
  const dir = fs.mkdtempSync(path.join(tmpBase, 'cap-'));
  const outPath = path.join(dir, 'out.txt');
  const errPath = path.join(dir, 'err.txt');
  let status = null;
  let error = null;
  let outFd = null;
  let errFd = null;
  try {
    outFd = fs.openSync(outPath, 'w');
    errFd = fs.openSync(errPath, 'w');
    const res = spawnSync(cmd, args, {
      cwd: opts.cwd || ROOT,
      env: opts.env || process.env,
      windowsHide: true,
      stdio: ['ignore', outFd, errFd],
    });
    status = res.status;
    error = res.error || null;
  } finally {
    if (outFd != null) try { fs.closeSync(outFd); } catch { /* ignore */ }
    if (errFd != null) try { fs.closeSync(errFd); } catch { /* ignore */ }
  }
  let stdout = '';
  let stderr = '';
  try { stdout = fs.readFileSync(outPath, 'utf8'); } catch { /* ignore */ }
  try { stderr = fs.readFileSync(errPath, 'utf8'); } catch { /* ignore */ }
  try { fs.rmSync(dir, { recursive: true, force: true }); } catch { /* ignore */ }
  if (error) stderr += (stderr ? '\n' : '') + String(error.message || error);
  return { status, error, stdout, stderr };
}

function pad(n, w = 2) {
  return String(n).padStart(w, '0');
}

function stampNow(d = new Date()) {
  return (
    `${d.getFullYear()}${pad(d.getMonth() + 1)}${pad(d.getDate())}-` +
    `${pad(d.getHours())}${pad(d.getMinutes())}${pad(d.getSeconds())}`
  );
}

function fmt(n, digits = 3) {
  if (!Number.isFinite(n)) return String(n);
  const s = n.toFixed(digits);
  return s.replace(/\.?0+$/, '') || '0';
}

function oneLine(s) {
  return String(s == null ? '' : s)
    .replace(/\r?\n/g, ' / ')
    .slice(0, 400);
}

function expectRange(name, actual, min, max) {
  if (!Number.isFinite(actual)) throw new Error(`${name}: 实际不是数字 (${actual})`);
  if (actual < min || actual > max)
    throw new Error(`${name}: 期望 [${fmt(min)}, ${fmt(max)}] 实际 ${fmt(actual)}`);
}

function expectTrue(name, cond, detail) {
  if (!cond) throw new Error(`${name}${detail ? ': ' + detail : ''}`);
}

function deepEqual(a, b) {
  if (a === b) return true;
  if (typeof a !== typeof b) return false;
  if (a && b && typeof a === 'object') {
    if (Array.isArray(a) !== Array.isArray(b)) return false;
    if (Array.isArray(a)) {
      if (a.length !== b.length) return false;
      return a.every((v, i) => deepEqual(v, b[i]));
    }
    const ka = Object.keys(a);
    const kb = Object.keys(b);
    if (ka.length !== kb.length) return false;
    return ka.every((k) => Object.prototype.hasOwnProperty.call(b, k) && deepEqual(a[k], b[k]));
  }
  return false;
}

/** deepEqual 失败时给几个具体差异，方便报告直接看出哪项不一致。 */
function diffSummary(a, b, limit = 3) {
  if (!a || !b || typeof a !== 'object' || typeof b !== 'object') return `${JSON.stringify(a)} != ${JSON.stringify(b)}`;
  const keys = [...new Set([...Object.keys(a), ...Object.keys(b)])];
  const out = [];
  for (const k of keys) {
    if (!deepEqual(a[k], b[k])) out.push(`${k}: ${JSON.stringify(a[k])} != ${JSON.stringify(b[k])}`);
    if (out.length >= limit) break;
  }
  return out.join('; ') || 'key 数量/顺序不一致';
}

// ===================== 日志 =====================

function readLogText() {
  try {
    return fs.readFileSync(LOG, 'utf8');
  } catch {
    return '';
  }
}

function logLines() {
  const text = readLogText();
  if (!text) return [];
  const lines = text.split(/\r?\n/);
  // 文件末尾的换行会产生一个空元素；它会被下一次追加“占用”，
  // 若把它算进行号，扫描会永远差一行（实测 tab_timing 一条都匹配不到）。
  if (lines.length && lines[lines.length - 1] === '') lines.pop();
  return lines;
}

function lineCount() {
  return logLines().length;
}

/** 解析 `HH:mm:ss.fff` 成当天毫秒数；无时间戳返回 null。 */
function tsMs(line) {
  const m = /^(\d{2}):(\d{2}):(\d{2})\.(\d{3})/.exec(line || '');
  if (!m) return null;
  return ((+m[1] * 60 + +m[2]) * 60 + +m[3]) * 1000 + +m[4];
}

/** 日志只有时分秒：跨零点按 +24h 回卷，保证间隔不为负。 */
function gapMs(a, b) {
  let d = b - a;
  if (d < 0) d += 24 * 3600 * 1000;
  return d;
}

// ===================== 文件 / 进程 =====================

function readJson(p) {
  return JSON.parse(fs.readFileSync(p, 'utf8'));
}

async function waitJsonFile(p, timeoutMs) {
  const until = Date.now() + timeoutMs;
  let lastErr = null;
  while (Date.now() < until) {
    if (fs.existsSync(p)) {
      try {
        return readJson(p);
      } catch (e) {
        lastErr = e;
      }
    }
    await sleep(100);
  }
  throw new Error(`读不到合法 JSON: ${p}${lastErr ? ' (' + lastErr.message + ')' : ''}`);
}

function fileDigest(p) {
  try {
    const st = fs.statSync(p);
    const buf = fs.readFileSync(p);
    return {
      exists: true,
      mtimeMs: st.mtimeMs,
      size: buf.length,
      sha256: crypto.createHash('sha256').update(buf).digest('hex'),
    };
  } catch {
    return { exists: false, mtimeMs: null, size: null, sha256: null };
  }
}

function digestSame(a, b) {
  if (a.exists !== b.exists) return false;
  if (!a.exists) return true;
  return a.mtimeMs === b.mtimeMs && a.size === b.size && a.sha256 === b.sha256;
}

function isAlive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

// 本进程启动过的实例：万一脚本被 Ctrl+C / 管道截断，退出时尽量收尸。
const ACTIVE_PIDS = new Set();
function emergencyKillAll() {
  for (const pid of ACTIVE_PIDS) {
    spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true });
  }
  ACTIVE_PIDS.clear();
}
process.on('exit', emergencyKillAll);
process.on('SIGINT', () => {
  emergencyKillAll();
  process.exit(130);
});
process.on('SIGTERM', () => {
  emergencyKillAll();
  process.exit(143);
});

/** 进程可执行文件路径（用于确认 pid 不是复用的无关进程）。 */
function processImagePath(pid) {
  const res = capture(
    'powershell',
    ['-NoProfile', '-NonInteractive', '-Command', `(Get-Process -Id ${pid} -ErrorAction SilentlyContinue).Path`],
    {}
  );
  return ((res.stdout || '') + (res.stderr || '')).trim();
}

/**
 * 清理上次 verify 留下的孤儿实例：只扫自己的 shots/verify/**\/*.pid，
 * 且要求进程映像就是 bin 里的 Island.exe（避免误杀同名/复用 pid 的进程）。
 * 为什么需要：脚本被外部终止时 finally 不会跑，残留实例会一直往同一个 island.log 写
 * “测试切页”，污染后续 case 的时序断言（实际踩过）。
 */
async function sweepStaleInstances() {
  const root = path.join(ROOT, 'shots', 'verify');
  if (!fs.existsSync(root)) return;
  const files = [];
  const walk = (dir, depth) => {
    if (depth > 4) return;
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      const p = path.join(dir, e.name);
      if (e.isDirectory()) walk(p, depth + 1);
      else if (e.name.endsWith('.pid')) files.push(p);
    }
  };
  walk(root, 0);

  // PowerShell 的 stdout 走控制台代码页，中文路径会被 Node 按 UTF-8 解码成乱码；
  // 只比较相对构建目录的 ASCII 尾巴（bin\Release\net10.0-windows\Island.exe）。
  const imageTail =
    '\\' + path.relative(ROOT, EXE).split(/[\\/]+/).join('\\').toLowerCase();
  for (const f of files) {
    let pid = 0;
    try {
      pid = Number(fs.readFileSync(f, 'utf8').trim());
    } catch {
      continue;
    }
    if (!Number.isInteger(pid) || pid <= 0 || !isAlive(pid)) continue;
    const img = processImagePath(pid).replace(/\//g, '\\').toLowerCase();
    if (!img.endsWith(imageTail)) continue;
    spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true });
    if (await waitGone(pid, 2000)) {
      console.log(`[cleanup] 清理上次残留实例 pid=${pid} (${path.relative(ROOT, f)})`);
      try {
        fs.unlinkSync(f);
      } catch {
        /* 删不掉就留着，下次还会再查一遍 */
      }
    }
  }
}

async function waitGone(pid, timeoutMs) {
  const until = Date.now() + timeoutMs;
  while (Date.now() < until) {
    if (!isAlive(pid)) return true;
    await sleep(100);
  }
  return !isAlive(pid);
}

/** taskkill /PID <pid> /T /F，随后确认进程消失；最多重试 3 次。 */
async function killTree(pid) {
  for (let i = 0; i < 3; i++) {
    spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], {
      stdio: 'ignore',
      windowsHide: true,
    });
    if (await waitGone(pid, 2000)) {
      ACTIVE_PIDS.delete(pid);
      return true;
    }
  }
  const gone = !isAlive(pid);
  if (gone) ACTIVE_PIDS.delete(pid);
  return gone;
}

function rectOf(pid) {
  const res = capture('dotnet', ['exec', SHOT, '--rect', String(pid)], { cwd: ROOT });
  const out = ((res.stdout || '') + (res.stderr || '')).trim();
  const m = /^(-?\d+) (-?\d+) (\d+) (\d+)$/m.exec(out);
  if (res.status !== 0 || !m) {
    throw new Error(`Shot --rect 失败 (exit=${res.status}): ${out || '(无输出)'}`);
  }
  return { left: +m[1], top: +m[2], width: +m[3], height: +m[4], raw: m[0] };
}

async function rectOfWithRetry(pid, timeoutMs) {
  const until = Date.now() + timeoutMs;
  let lastErr = null;
  while (Date.now() < until) {
    try {
      return rectOf(pid);
    } catch (e) {
      lastErr = e;
      await sleep(250);
    }
  }
  throw lastErr || new Error('拿不到窗口矩形');
}

// ===================== 解析 =====================

function parseConfigLine(line) {
  const m =
    /配置: 收起 ([\d.]+)x([\d.]+) 展开 ([\d.]+) 行数 (\d+) 字号 ([\d.]+) 吉祥物 (True|False)/.exec(
      line || ''
    );
  if (!m) throw new Error('无法解析「配置」行: ' + (line || '(空)'));
  return {
    collapsedW: +m[1],
    collapsedH: +m[2],
    expandedW: +m[3],
    rows: +m[4],
    fontScale: +m[5],
    mascot: m[6] === 'True',
  };
}

function parseLocateLine(line) {
  const m =
    /定位\(([^)]*)\) monitor=(-?\d+),(-?\d+) (\d+)x(\d+) scale=([\d.]+).*?偏移=(-?[\d.]+),(-?[\d.]+)/.exec(
      line || ''
    );
  if (!m) throw new Error('无法解析「定位」行（ISLAND_DEBUG_LAYOUT 生效了吗？）: ' + (line || '(空)'));
  return {
    reason: m[1],
    monitorLeft: +m[2],
    monitorTop: +m[3],
    monitorW: +m[4],
    monitorH: +m[5],
    scale: +m[6],
    offsetX: +m[7],
    offsetY: +m[8],
  };
}

/** 与 Theme.WindowHeight 公式一致。 */
function windowHeightDip(rows) {
  const content = Math.max(rows * ROW_H, PERF_CONTENT_H);
  const inner = TAB_TOP_PAD + TAB_ROW_H + TAB_GAP + content + BOTTOM_PAD;
  return Math.ceil(inner + WINDOW_EXTRA);
}

function windowWidthDip(expandedW) {
  return expandedW + SHADOW_PAD * 2;
}

/** 在基线之后同步扫描匹配行，返回最后一处。 */
function findLastLine(re, baseline) {
  const lines = logLines();
  for (let i = lines.length - 1; i >= baseline; i--) if (re.test(lines[i])) return lines[i];
  return null;
}

// ===================== case 上下文 =====================

class CaseCtx {
  constructor(def, dir, keep) {
    this.def = def;
    this.dir = dir;
    this.settingsDir = path.join(dir, 'settings');
    this.settingsPath = path.join(this.settingsDir, 'settings.json');
    this.keep = keep;
    this.start = Date.now();
    this.deadline = this.start + CASE_TIMEOUT_MS;
    this.phases = [];
    this.segments = [];   // 每个已结束 phase 的日志行（多 phase case 的证据要全带上）
    this.pid = null;
    this.baseline = 0;
    this.extra = {};
  }

  remaining(ms) {
    const left = this.deadline - Date.now();
    if (left <= 0) throw new Error(`case 超过 ${CASE_TIMEOUT_MS / 1000}s 预算`);
    return Math.min(ms, left);
  }

  appended() {
    return logLines().slice(this.baseline);
  }

  async launch(suffix, env = {}) {
    if (this.pid != null && isAlive(this.pid)) await killTree(this.pid);
    if (this.phases.length) {
      this.segments.push({
        suffix: this.phases[this.phases.length - 1].suffix,
        lines: logLines().slice(this.baseline),
      });
    }
    this.pid = null;
    this.baseline = lineCount();
    const fullEnv = {
      ...process.env,
      ISLAND_NO_TRAY: '1',
      ISLAND_MOCK: MOCK_IDLE,
      ISLAND_SETTINGS_DIR: this.settingsDir,
      ISLAND_INSTANCE_SUFFIX: suffix,
      ...env,
    };
    const pidFile = path.join(this.dir, suffix + '.pid');
    const res = capture(process.execPath, [LAUNCH, EXE, pidFile], {
      cwd: ROOT,
      env: fullEnv,
    });
    const out = ((res.stdout || '') + ' ' + (res.stderr || '')).trim();
    const pid = Number((res.stdout || '').trim().split(/\s+/).filter(Boolean).pop());
    if (res.status !== 0 || !Number.isInteger(pid) || pid <= 0) {
      throw new Error(`启动失败 (exit=${res.status}): ${oneLine(out)}`);
    }
    this.pid = pid;
    ACTIVE_PIDS.add(pid);
    this.phases.push({ suffix, pid, env: fullEnv, pidFile });
    return pid;
  }

  async waitLog(re, timeoutMs = 8000, label) {
    const budget = this.remaining(timeoutMs);
    const until = Date.now() + budget;
    while (Date.now() < until) {
      const lines = logLines();
      for (let i = this.baseline; i < lines.length; i++) {
        if (re.test(lines[i])) return { line: lines[i], index: i, ts: tsMs(lines[i]) };
      }
      await sleep(100);
    }
    throw new Error(`等待日志 ${label || re} 超时（${budget}ms）`);
  }

  async killCurrent() {
    if (this.pid == null) return;
    const pid = this.pid;
    this.pid = null;
    const ok = await killTree(pid);
    if (!ok) throw new Error(`进程 ${pid} kill 失败（3 次重试后仍存活）`);
  }

  copySettings(name) {
    if (!fs.existsSync(this.settingsPath)) return false;
    fs.copyFileSync(this.settingsPath, path.join(this.dir, name));
    return true;
  }
}

// ===================== 证据 / 报告 =====================

function writeEvidence(ctx, status, reason) {
  const appended = ctx.appended();

  // cmd.txt
  const cmd = [];
  cmd.push(`# case ${ctx.def.id}`);
  cmd.push(`# time ${new Date().toISOString()}`);
  cmd.push(`exe: ${EXE}`);
  cmd.push(`cwd: ${ROOT}`);
  cmd.push(`settings dir: ${ctx.settingsDir}`);
  cmd.push(`log: ${LOG}`);
  cmd.push('phases:');
  for (const p of ctx.phases) {
    cmd.push(`  [${p.suffix}] pid=${p.pid}`);
    const keys = Object.keys(p.env).filter((k) => k.startsWith('ISLAND_')).sort();
    for (const k of keys) cmd.push(`    ${k}=${p.env[k]}`);
  }
  cmd.push('  # 其余继承自父进程的环境变量省略');
  fs.writeFileSync(path.join(ctx.dir, 'cmd.txt'), cmd.join('\n') + '\n', 'utf8');

  // log-tail.txt：所有 phase 的前 30 行 + 关键行 + 失败时最后 30 行，不整份复制
  const multi = ctx.phases.length > 1;
  const lastSuffix = ctx.phases.length ? ctx.phases[ctx.phases.length - 1].suffix : '?';
  const all = [];
  for (const seg of ctx.segments) {
    for (const l of seg.lines) all.push(multi ? `[${seg.suffix}] ${l}` : l);
  }
  for (const l of appended) all.push(multi ? `[${lastSuffix}] ${l}` : l);

  const idx = new Set();
  for (let i = 0; i < Math.min(30, all.length); i++) idx.add(i);
  const KEY =
    /窗口就绪|配置: 收起|定位\(|高度请求|测试切页|设置导出|设置导入完成|调试恢复默认|设置导入|\[ERR\]|面板 h=/;
  all.forEach((l, i) => {
    if (KEY.test(l)) idx.add(i);
  });
  if (status === 'FAIL') {
    for (let i = Math.max(0, all.length - 30); i < all.length; i++) idx.add(i);
  }
  const picked = [...idx].sort((a, b) => a - b).slice(0, 200);
  const logOut = [];
  logOut.push(`# case ${ctx.def.id} status=${status} phases=${ctx.phases.length}`);
  if (reason) logOut.push('# reason: ' + oneLine(reason));
  logOut.push(
    `# 日志共 ${all.length} 行（含各 phase）；只列前 30 行 + 关键行${status === 'FAIL' ? ' + 最后 30 行' : ''}`
  );
  logOut.push(`# 完整日志: ${LOG}`);
  logOut.push('');
  for (const i of picked) logOut.push(all[i]);
  if (all.length > picked.length) logOut.push(`... 省略 ${all.length - picked.length} 行`);
  fs.writeFileSync(path.join(ctx.dir, 'log-tail.txt'), logOut.join('\n') + '\n', 'utf8');

  // rect.txt
  const rectLines = [];
  if (ctx.extra.rectRaw) {
    rectLines.push('raw: ' + ctx.extra.rectRaw);
    if (ctx.extra.rectParsed) {
      rectLines.push(
        `parsed: left=${ctx.extra.rectParsed.left} top=${ctx.extra.rectParsed.top} ` +
          `w=${ctx.extra.rectParsed.width} h=${ctx.extra.rectParsed.height}`
      );
    }
    if (ctx.extra.scale != null) rectLines.push('scale: ' + ctx.extra.scale);
    if (ctx.extra.expect) rectLines.push('expect: ' + ctx.extra.expect);
    if (ctx.extra.delta) rectLines.push('delta: ' + ctx.extra.delta);
    if (ctx.extra.locateLine) rectLines.push('locate: ' + ctx.extra.locateLine);
  } else {
    rectLines.push('（本 case 未测量窗口矩形）');
  }
  fs.writeFileSync(path.join(ctx.dir, 'rect.txt'), rectLines.join('\n') + '\n', 'utf8');

  // settings 副本
  if (!ctx.copySettings('settings.json')) {
    fs.writeFileSync(path.join(ctx.dir, 'settings.missing.txt'), 'settings.json 不存在\n', 'utf8');
  }
}

function cell(s) {
  return String(s == null ? '' : s)
    .replace(/\|/g, '\\|')
    .replace(/\r?\n/g, '<br>');
}

function writeReport(results, meta) {
  const passed = results.filter((r) => r.status === 'PASS').length;
  const failed = results.length - passed;
  const L = [];
  L.push(`# verify 报告 ${meta.stamp}`);
  L.push('');
  L.push(`- 被测程序: \`${EXE}\``);
  L.push(`- 日志: \`${LOG}\``);
  L.push(`- 总耗时: **${meta.totalSeconds.toFixed(1)}s**`);
  L.push(`- 真实配置保护: ${meta.realChanged ? '**FAIL — 真实 settings.json 被改动**' : '通过（mtime + sha256 未变）'}`);
  L.push('');
  L.push('| case | 状态 | 耗时 | 关键数值 | 失败原因 |');
  L.push('|---|---|---:|---|---|');
  for (const r of results) {
    L.push(
      `| ${r.id} | ${r.status} | ${r.duration.toFixed(2)}s | ${cell(r.metrics) || '—'} | ${cell(r.reason) || '—'} |`
    );
  }
  L.push('');
  L.push(`**${passed} passed, ${failed} failed**`);
  L.push('');
  L.push('> 断言只覆盖数值/时序，不做像素比对；每个 case 的原始证据见同目录 `<case>/`（cmd.txt / log-tail.txt / rect.txt / settings 副本）。');
  fs.writeFileSync(path.join(meta.outRoot, 'report.md'), L.join('\n') + '\n', 'utf8');
}

// ===================== 等待辅助（跨行） =====================

async function waitPerfHeight(ctx, timeoutMs) {
  const budget = ctx.remaining(timeoutMs);
  const until = Date.now() + budget;
  let scan = ctx.baseline;
  let pending = null;
  while (Date.now() < until) {
    const lines = logLines();
    for (; scan < lines.length; scan++) {
      const l = lines[scan];
      let m = /测试切页 -> (\w+)/.exec(l);
      if (m) {
        pending = { page: m[1], line: l, ts: tsMs(l) };
        continue;
      }
      m = /高度请求 h=([\d.]+) .*总高=([\d.]+)/.exec(l);
      if (m && pending && pending.page === 'perf') {
        return {
          height: +m[1],
          total: +m[2],
          line: l,
          ts: tsMs(l),
          tabLine: pending.line,
          tabTs: pending.ts,
        };
      }
    }
    await sleep(100);
  }
  throw new Error('12s 内没有等到 perf 页的「高度请求」（ISLAND_TEST_TABS/FORCE_EXPAND 生效？）');
}

async function collectTabPairs(ctx, needValid, threshold, maxMs) {
  const budget = ctx.remaining(maxMs);
  const until = Date.now() + budget;
  let scan = ctx.baseline;
  let pending = null;
  const pairs = [];
  while (Date.now() < until) {
    const lines = logLines();
    for (; scan < lines.length; scan++) {
      const l = lines[scan];
      let m = /测试切页 -> (\w+)/.exec(l);
      if (m) {
        pending = { page: m[1], line: l, ts: tsMs(l) };
        continue;
      }
      m = /高度请求 h=([\d.]+)/.exec(l);
      if (m && pending) {
        const t = tsMs(l);
        if (pending.ts != null && t != null) {
          pairs.push({
            page: pending.page,
            gap: gapMs(pending.ts, t),
            tabLine: pending.line,
            heightLine: l,
            tabTs: pending.ts,
            heightTs: t,
            tabClock: (pending.line || '').slice(0, 12),
            heightClock: (l || '').slice(0, 12),
          });
        }
        pending = null;
      }
    }
    if (pairs.filter((p) => p.gap < threshold).length >= needValid) break;
    await sleep(100);
  }
  return pairs;
}

// ===================== 5 个 case =====================

const CASES = [
  {
    id: 'startup',
    async run(ctx) {
      const pid = await ctx.launch('startup');
      const ready = await ctx.waitLog(/窗口就绪 /, 8000, '窗口就绪');
      const cfgLine = findLastLine(/配置: 收起 /, ctx.baseline);
      if (!cfgLine) throw new Error('没有找到「配置: 收起」行');
      const cfg = parseConfigLine(cfgLine);
      const settings = await waitJsonFile(ctx.settingsPath, 2000);
      const isl = settings.island || {};
      expectTrue(
        '配置.收起宽 = settings.island.CollapsedWidth',
        Math.abs(cfg.collapsedW - Number(isl.CollapsedWidth)) <= 0.5,
        `${cfg.collapsedW} vs ${isl.CollapsedWidth}`
      );
      expectTrue(
        '配置.收起高 = settings.island.CollapsedHeight',
        Math.abs(cfg.collapsedH - Number(isl.CollapsedHeight)) <= 0.5,
        `${cfg.collapsedH} vs ${isl.CollapsedHeight}`
      );
      expectTrue(
        '配置.展开宽 = settings.island.ExpandedWidth',
        Math.abs(cfg.expandedW - Number(isl.ExpandedWidth)) <= 0.5,
        `${cfg.expandedW} vs ${isl.ExpandedWidth}`
      );
      expectTrue(
        '配置.行数 = settings.island.MaxRows',
        cfg.rows === Number(isl.MaxRows),
        `${cfg.rows} vs ${isl.MaxRows}`
      );
      expectTrue(
        '配置.字号 = settings.island.FontScale',
        Math.abs(cfg.fontScale - Number(isl.FontScale)) <= 0.005,
        `${cfg.fontScale} vs ${isl.FontScale}`
      );
      expectTrue(
        '配置.吉祥物 = settings.island.Mascot',
        cfg.mascot === Boolean(isl.Mascot),
        `${cfg.mascot} vs ${isl.Mascot}`
      );
      const errs = ctx.appended().filter((l) => l.includes('[ERR]'));
      expectTrue('日志无 [ERR]', errs.length === 0, errs.slice(0, 3).join(' | '));
      expectTrue('进程存活', isAlive(pid), `pid ${pid} 已退出`);

      const m = /窗口就绪 ([\d.]+)x([\d.]+) dpi=([\d.]+)/.exec(ready.line);
      ctx.extra.ready = m ? `${m[1]}x${m[2]} dpi=${m[3]}` : ready.line;
      return {
        metrics:
          `ready ${m ? `${fmt(+m[1], 1)}x${fmt(+m[2], 1)} dpi=${m[3]}` : '?'}; ` +
          `cfg ${cfg.collapsedW}x${cfg.collapsedH}/${cfg.expandedW} rows=${cfg.rows} ` +
          `font=${cfg.fontScale.toFixed(2)} mascot=${cfg.mascot}; errors=0; alive`,
      };
    },
  },

  {
    id: 'geometry',
    async run(ctx) {
      const pid = await ctx.launch('geometry', { ISLAND_DEBUG_LAYOUT: '1' });
      const loc = await ctx.waitLog(/定位\(启动\) monitor=/, 8000, '定位(启动)');
      const g = parseLocateLine(loc.line);
      if (!(g.scale > 0)) throw new Error('scale 解析失败: ' + g.scale);

      const settings = await waitJsonFile(ctx.settingsPath, 2000);
      const isl = settings.island || {};
      const expandedW = Number(isl.ExpandedWidth);
      const rows = Number(isl.MaxRows);
      const topGap = Number(isl.TopGap);

      const rect = await rectOfWithRetry(pid, 3000);
      const expW = windowWidthDip(expandedW) * g.scale;
      const expH = windowHeightDip(rows) * g.scale;
      const expTop = g.monitorTop + (topGap - SHADOW_PAD + g.offsetY) * g.scale;

      ctx.extra.rectRaw = rect.raw;
      ctx.extra.rectParsed = rect;
      ctx.extra.scale = g.scale;
      ctx.extra.locateLine = loc.line;
      ctx.extra.expect = `width=${fmt(expW)} height=${fmt(expH)} top=${fmt(expTop)}`;
      ctx.extra.delta =
        `dW=${fmt(rect.width - expW)} dH=${fmt(rect.height - expH)} dTop=${fmt(rect.top - expTop)}`;

      expectRange('rect 宽', rect.width, expW - 2, expW + 2);
      expectRange('rect 高', rect.height, expH - 2, expH + 2);
      expectRange('rect top', rect.top, expTop - 2, expTop + 2);

      return {
        metrics:
          `rect ${rect.width}x${rect.height} @ scale ${g.scale.toFixed(2)} ` +
          `expect ${fmt(expW)}x${fmt(expH)}; top ${rect.top} (expect ${fmt(expTop)})`,
      };
    },
  },

  {
    id: 'perf_page',
    async run(ctx) {
      // 首次展开是直接按 TotalHeight 定高，不会产生「高度请求」；用一次切回 perf 触发真实请求。
      await ctx.launch('perf_page', {
        ISLAND_FORCE_EXPAND: '1',
        ISLAND_PAGE: 'perf',
        ISLAND_DEBUG_LAYOUT: '1',
        ISLAND_TEST_TABS: '1',
      });
      const hit = await waitPerfHeight(ctx, 12000);
      const expected = PANEL_CHROME + PERF_CONTENT_H; // 61 + 364
      ctx.extra.heightLine = hit.line;
      ctx.extra.formula = `chrome ${PANEL_CHROME} + PerfPage.ContentHeight ${PERF_CONTENT_H} = ${expected}`;

      expectRange('高度请求 h', hit.height, expected - 3, expected + 3);
      expectRange('总高 - h', Math.abs(hit.total - hit.height), 0, 1);

      return {
        metrics:
          `高度请求 h=${hit.height.toFixed(1)} 总高=${hit.total.toFixed(1)} ` +
          `(chrome ${PANEL_CHROME} + ${PERF_CONTENT_H} = ${expected})`,
      };
    },
  },

  {
    id: 'tab_timing',
    async run(ctx) {
      await ctx.launch('tab_timing', {
        ISLAND_TEST_TABS: '1',
        ISLAND_DEBUG_LAYOUT: '1',
      });
      const threshold = TAB_GAP_MAX_MS;
      const pairs = await collectTabPairs(ctx, 3, threshold, 14000);
      const valid = pairs.filter((p) => p.gap < threshold);
      if (valid.length < 3) {
        const sample = pairs
          .slice(0, 3)
          .map((p) => `${p.tabClock} -> ${p.heightClock} (${p.gap}ms)`)
          .join('; ');
        throw new Error(
          `期望 ≥3 组「测试切页 → 高度请求」间隔 <${threshold}ms；` +
            `实际 ${valid.length}/${pairs.length} 组` +
            (pairs.length ? `（${pairs.map((p) => p.gap + 'ms').join(', ')}）` : '（没有配对）') +
            (sample ? `；样本 ${sample}` : '')
        );
      }
      const maxGap = Math.max(...pairs.map((p) => p.gap));
      ctx.extra.pairs = pairs;
      const first = valid[0];
      return {
        metrics:
          `${valid.length}/${pairs.length} 组 <${threshold}ms; max gap ${maxGap}ms; ` +
          `${first.tabClock} -> ${first.heightClock} (${first.gap}ms)`,
      };
    },
  },

  {
    id: 'settings_roundtrip',
    async run(ctx) {
      const exportPath = path.join(ctx.settingsDir, 'export.json');

      // --- 第 1 次：导出 ---
      await ctx.launch('settings_export', {
        ISLAND_OPEN_SETTINGS: '1',
        ISLAND_SETTINGS_EXPORT: exportPath,
      });
      await ctx.waitLog(/设置导出 -> /, 10000, '设置导出');
      await sleep(250);
      if (!fs.existsSync(exportPath)) throw new Error('导出文件不存在: ' + exportPath);
      const exported = readJson(exportPath);
      expectTrue(
        '导出文件含 island/position/schema',
        exported.island && typeof exported.island === 'object' && exported.position && typeof exported.schema === 'number',
        'keys=' + Object.keys(exported).join(',')
      );
      ctx.copySettings('settings-1.json');
      fs.copyFileSync(exportPath, path.join(ctx.dir, 'export-original.json'));
      // 后面会改内存里的 exported；恢复默认要和「导出当时的 island」比，先留一份原始快照。
      const defaultIsland = readJson(path.join(ctx.dir, 'export-original.json')).island;

      const originalWidth = Number(exported.island.ExpandedWidth);
      const collapsed = Number(exported.island.CollapsedWidth);
      const newWidth = Math.max(collapsed + 60, Math.min(400, Math.round(originalWidth * 0.85)));
      if (newWidth === originalWidth) throw new Error('测试宽度没有变化: ' + originalWidth);
      exported.island.ExpandedWidth = newWidth;
      fs.writeFileSync(exportPath, JSON.stringify(exported, null, 2) + '\n', 'utf8');
      fs.copyFileSync(exportPath, path.join(ctx.dir, 'export-modified.json'));

      // --- 第 2 次：导入改小的宽度 ---
      await ctx.launch('settings_import', {
        ISLAND_OPEN_SETTINGS: '1',
        ISLAND_SETTINGS_IMPORT: exportPath,
      });
      await ctx.waitLog(/设置导入完成/, 10000, '设置导入完成');
      await sleep(300);
      const afterImport = await waitJsonFile(ctx.settingsPath, 2000);
      expectTrue(
        '导入后 island.ExpandedWidth = 导出文件里的值',
        Math.abs(Number(afterImport.island.ExpandedWidth) - newWidth) <= 0.01,
        `${afterImport.island.ExpandedWidth} vs ${newWidth}`
      );
      ctx.copySettings('settings-2.json');

      // --- 第 3 次：恢复默认（island 回默认，position 保留） ---
      const withPos = afterImport;
      withPos.position = { monitor: '\\\\.\\DISPLAY1', offset_x: 96, offset_y: 48 };
      fs.writeFileSync(ctx.settingsPath, JSON.stringify(withPos, null, 2) + '\n', 'utf8');
      ctx.copySettings('settings-pre-reset.json');

      await ctx.launch('settings_reset', {
        ISLAND_OPEN_SETTINGS: '1',
        ISLAND_SETTINGS_RESET: '1',
      });
      await ctx.waitLog(/调试恢复默认: 完成/, 10000, '调试恢复默认');
      await sleep(300);
      const afterReset = await waitJsonFile(ctx.settingsPath, 2000);
      expectTrue(
        '恢复默认后 island = 导出时的默认配置',
        deepEqual(afterReset.island, defaultIsland),
        diffSummary(afterReset.island, defaultIsland)
      );
      expectTrue(
        '恢复默认不清 position',
        afterReset.position &&
          Math.abs(Number(afterReset.position.offset_x) - 96) <= 0.01 &&
          Math.abs(Number(afterReset.position.offset_y) - 48) <= 0.01,
        'position=' + JSON.stringify(afterReset.position)
      );
      ctx.copySettings('settings-3.json');

      return {
        metrics:
          `export keys ok; ExpandedWidth ${originalWidth} -> ${newWidth} (imported); ` +
          `reset island=default, position 96,48 kept`,
      };
    },
  },
];

// ===================== 执行 =====================

async function runCase(def, outRoot) {
  const dir = path.join(outRoot, def.id);
  const settingsDir = path.join(dir, 'settings');
  fs.mkdirSync(settingsDir, { recursive: true });

  const ctx = new CaseCtx(def, dir, ARGS.keep);
  let status = 'PASS';
  let reason = '';
  let metrics = '';
  const t0 = Date.now();
  try {
    const r = (await def.run(ctx)) || {};
    metrics = r.metrics || '';
    if (r.evidence) Object.assign(ctx.extra, r.evidence);
  } catch (e) {
    status = 'FAIL';
    reason = oneLine(e && e.message ? e.message : String(e));
  } finally {
    try {
      await ctx.killCurrent();
    } catch (e) {
      status = 'FAIL';
      reason = oneLine((reason ? reason + ' / ' : '') + 'kill: ' + (e && e.message));
    }
    try {
      writeEvidence(ctx, status, reason);
    } catch (e) {
      console.error(`[warn] 写证据失败 ${def.id}: ${e.message}`);
    }
    if (!ARGS.keep) {
      try {
        fs.rmSync(settingsDir, { recursive: true, force: true });
      } catch {
        /* 清理失败不影响结果 */
      }
    }
  }

  return {
    id: def.id,
    status,
    duration: (Date.now() - t0) / 1000,
    metrics,
    reason,
    dir,
  };
}

async function main() {
  if (!fs.existsSync(EXE)) {
    console.error('缺少 ' + EXE);
    console.error('先构建: node .tools/dev.mjs build（或 dotnet build Island.csproj -c Release）');
    return 1;
  }
  if (!fs.existsSync(SHOT)) {
    console.error('缺少 ' + SHOT + '（截图/矩形工具）');
    return 1;
  }

  const stamp = stampNow();
  let outRoot = path.join(ROOT, 'shots', 'verify', stamp);
  // 同一秒内连跑两次 --only 时避免复用目录（默认格式保持 <yyyyMMdd-HHmmss>）
  for (let n = 2; fs.existsSync(outRoot); n++) {
    outRoot = path.join(ROOT, 'shots', 'verify', `${stamp}-${n}`);
  }
  fs.mkdirSync(outRoot, { recursive: true });

  try {
    await sweepStaleInstances();
  } catch (e) {
    console.error('[warn] 清理残留实例失败（继续）: ' + e.message);
  }

  const beforeReal = fileDigest(REAL_SETTINGS);
  const defs = ARGS.only ? CASES.filter((c) => ARGS.only.includes(c.id)) : CASES;

  // --json 时 stdout 只留 JSON（进度走 stderr），方便管道里直接 JSON.parse
  const say = ARGS.json ? (s) => console.error(s) : (s) => console.log(s);
  say(`verify ${stamp} -> ${outRoot}`);
  say(`cases: ${defs.map((d) => d.id).join(', ')}`);
  const t0 = Date.now();
  const results = [];
  for (const def of defs) {
    const r = await runCase(def, outRoot);
    results.push(r);
    say(
      `${r.status.padEnd(4)} ${r.id.padEnd(18)} ${r.duration.toFixed(2)}s  ` +
        (r.status === 'PASS' ? r.metrics : r.reason)
    );
  }
  const totalSeconds = (Date.now() - t0) / 1000;

  const afterReal = fileDigest(REAL_SETTINGS);
  const realChanged = !digestSame(beforeReal, afterReal);
  if (realChanged) {
    console.error('!! 真实 settings.json 被改动了（mtime/sha256 变化）: ' + REAL_SETTINGS);
    console.error('   before: ' + JSON.stringify(beforeReal));
    console.error('   after : ' + JSON.stringify(afterReal));
  }

  const passed = results.filter((r) => r.status === 'PASS').length;
  const failed = results.length - passed;
  const summary = `${passed} passed, ${failed} failed`;
  const reportPath = path.relative(ROOT, path.join(outRoot, 'report.md'));

  writeReport(results, { stamp, outRoot, totalSeconds, realChanged });

  if (ARGS.json) {
    process.stdout.write(
      JSON.stringify(
        {
          stamp,
          totalSeconds: +totalSeconds.toFixed(2),
          passed,
          failed,
          report: reportPath,
          realSettings: { path: REAL_SETTINGS, before: beforeReal, after: afterReal, changed: realChanged },
          cases: results.map((r) => ({
            id: r.id,
            status: r.status,
            durationSeconds: +r.duration.toFixed(2),
            metrics: r.metrics,
            reason: r.reason,
            evidenceDir: path.relative(ROOT, r.dir),
          })),
        },
        null,
        2
      ) + '\n'
    );
  } else {
    say('');
    say(`${summary} (${totalSeconds.toFixed(1)}s)`);
    say(`report: ${reportPath}`);
  }

  return failed === 0 && !realChanged ? 0 : 1;
}

main()
  .then((code) => {
    process.exitCode = code;
  })
  .catch((e) => {
    console.error('verify 崩溃: ' + (e && e.stack ? e.stack : e));
    process.exitCode = 1;
  });
