#!/usr/bin/env node
// tests/bridge.mjs — 真实 DSH 桥接（bridge/bridge.mjs）的离线自动化测试
//
// 用法: node tests/bridge.mjs
// 零外部依赖（Node 内置 http/zlib/zstd）；不需要真实 DSH 安装、不读取 ~/.dsh、不访问外网。
// 在临时目录（.tools/obj 下，测试后删除）构造合成 DSH_HOME：
//   sessions/<ws>/<session-dir>/session.v4.jsonl.zstd  多帧 zstd 拼接的 JSONL 事件日志
//   storages/cost-meter/ledger.json                     花费账本（CNY 7.2 折算）
//   storages/workspace.json                             工作区标题映射
//   profiles/*/node_modules/dsh-cost-meter/lib/*.js     假的 dsh-cost-meter（仅测试动态加载协议）
// 然后在随机端口启动真实 bridge/bridge.mjs，断言 /status 的协议字段、状态推导、待审批 / 待提问、
// 多帧读取与追加增量、无插件 / 有插件 / 旧版插件时的花费字段、只读 HTTP 行为与调试日志不含标题。

import fs from 'node:fs';
import path from 'node:path';
import http from 'node:http';
import net from 'node:net';
import zlib from 'node:zlib';
import { spawn, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const BRIDGE = path.join(ROOT, 'bridge', 'bridge.mjs');
const OBJ_DIR = path.join(ROOT, '.tools', 'obj');

let total = 0;
let failures = 0;
function ok(name, cond, detail) {
  total++;
  if (cond) {
    console.log('  ok   ' + name);
  } else {
    failures++;
    console.log('  FAIL ' + name + (detail ? '  [' + String(detail).slice(0, 800) + ']' : ''));
  }
}
function eq(name, actual, expected) {
  const a = JSON.stringify(actual);
  const e = JSON.stringify(expected);
  ok(name, a === e, a === e ? '' : `actual=${a} expected=${e}`);
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const MIN = 60_000;

// ---------------------------------------------------------------------------
// 合成 DSH_HOME（全部是虚构数据；绝不复制真实会话 / 标题 / 路径）
// ---------------------------------------------------------------------------
const WS = {
  acme: 'D:\\demo\\acme-api',
  notes: 'D:\\demo\\notes-web',
  docs: 'D:\\demo\\docs-site',
  legacy: 'D:\\demo\\legacy-cli',
};

const TITLE_A = '合成任务 Alpha';
const TITLE_B = '合成任务 Beta';
const TITLE_C = '合成任务 Gamma';
const TITLE_D = '合成任务 Delta';
const QUESTION_B = '分页默认每页 20 条还是 50 条？';
const REASON_A = '准备执行发布脚本，是否允许？';

function envEvent(type, time, seq, data) {
  return data === undefined ? { type, time, seq } : { type, time, seq, data };
}

function zstdFrame(events) {
  const text = events.map((e) => JSON.stringify(e)).join('\n') + '\n';
  return zlib.zstdCompressSync(Buffer.from(text, 'utf8'));
}

function countZstdFrames(buf) {
  let n = 0;
  for (let i = 0; i + 4 <= buf.length; i++) {
    if (buf.readUInt32LE(i) === 0xfd2fb528) n++;
  }
  return n;
}

function buildFixture(now) {
  const tA = now - 5 * MIN;
  const tB = now - 8 * MIN;
  const tC = now - 30 * MIN;
  const tD = now - 22 * MIN;

  // A：运行中，待审批（3 帧初始 + 之后追加的第 4 帧）
  const aFrame1 = [
    { type: 'session', time: tA, seq: 1, id: 'session-demo-0001', cwd: WS.acme, createdAt: tA },
    envEvent('session/title', tA + 100, 2, { title: TITLE_A }),
    envEvent('request/header', tA + 200, 3, {
      header: { config: { provider: 'opencode-go', model: 'deepseek-v4.1-flash' } },
    }),
  ];
  const aFrame2 = [
    envEvent('turn/start', tA + 1000, 4, { turn: 1 }),
    envEvent('step/start', tA + 1100, 5, { turn: 1, step: 1 }),
    envEvent('tool/call', tA + 1200, 6, {
      callId: 'call-a1', name: 'write', arguments: { file_path: 'D:\\demo\\acme-api\\notes.md' },
    }),
    envEvent('tool/result', tA + 1300, 7, { message: { toolCallId: 'call-a1', isError: false } }),
    envEvent('assistant/message', tA + 1400, 8, {
      turn: 1, step: 1,
      usage: { inputTokens: 12, outputTokens: 3 },
      message: { source: { provider: 'opencode-go', model: 'deepseek-v4.1-flash' } },
    }),
  ];
  const aFrame3 = [
    envEvent('step/start', tA + 1500, 9, { turn: 1, step: 2 }),
    envEvent('tool/call', tA + 1600, 10, { callId: 'call-a2', name: 'pwsh', arguments: { command: 'npm run deploy' } }),
    envEvent('approval/asked', tA + 1700, 11, { id: 'appr-1', toolName: 'shell', callId: 'call-a2', reason: REASON_A }),
  ];
  const aAppend = [
    envEvent('tool/result', tA + 1800, 12, { message: { toolCallId: 'call-a2', isError: false } }),
    envEvent('approval/decided', tA + 1900, 13, { id: 'appr-1' }),
    envEvent('step/start', tA + 2000, 14, { turn: 1, step: 3 }),
    envEvent('tool/call', tA + 2100, 15, {
      callId: 'call-a3', name: 'read', arguments: { file_path: 'D:\\demo\\acme-api\\README.md' },
    }),
  ];

  // B：运行中，等待回答（ask_user_question 挂起）
  const bFrame1 = [
    { type: 'session', time: tB, seq: 1, id: 'session-demo-0002', cwd: WS.notes, createdAt: tB },
    envEvent('session/title', tB + 100, 2, { title: TITLE_B }),
    envEvent('request/header', tB + 200, 3, {
      header: { config: { provider: 'deepseek-account', model: 'deepseek-v4.1-flash' } },
    }),
  ];
  const bFrame2 = [
    envEvent('turn/start', tB + 1000, 4, { turn: 1 }),
    envEvent('step/start', tB + 1100, 5, { turn: 1, step: 1 }),
    envEvent('tool/call', tB + 1200, 6, {
      callId: 'call-b1', name: 'ask_user_question', arguments: { questions: [{ question: QUESTION_B }] },
    }),
  ];

  // C：已正常结束（idle），带 usage（供花费测试）
  const cFrame1 = [
    { type: 'session', time: tC, seq: 1, id: 'session-demo-0003', cwd: WS.docs, createdAt: tC },
    envEvent('session/title', tC + 100, 2, { title: TITLE_C }),
  ];
  const cFrame2 = [
    envEvent('turn/start', tC + 1000, 3, { turn: 1 }),
    envEvent('step/start', tC + 1100, 4, { turn: 1, step: 1 }),
    envEvent('tool/call', tC + 1200, 5, { callId: 'call-c1', name: 'read', arguments: { file_path: 'D:\\demo\\docs-site\\index.md' } }),
    envEvent('tool/result', tC + 1300, 6, { message: { toolCallId: 'call-c1', isError: false } }),
    envEvent('assistant/message', tC + 1400, 7, {
      turn: 1, step: 1,
      usage: { inputTokens: 20, outputTokens: 5 },
      message: { source: { provider: 'deepseek-account', model: 'deepseek-v4.1-flash' } },
    }),
    envEvent('turn/end', tC + 1500, 8, { turn: 1 }),
  ];

  // D：本轮未收尾且 15 分钟无事件 → paused
  const dFrame1 = [
    { type: 'session', time: tD, seq: 1, id: 'session-demo-0004', cwd: WS.legacy, createdAt: tD },
    envEvent('session/title', tD + 100, 2, { title: TITLE_D }),
    envEvent('turn/start', tD + 1000, 3, { turn: 1 }),
    envEvent('step/start', tD + 1100, 4, { turn: 1, step: 1 }),
    envEvent('tool/call', tD + 1200, 5, { callId: 'call-d1', name: 'glob', arguments: { pattern: '*.md', path: 'D:\\demo\\legacy-cli' } }),
    envEvent('tool/result', tD + 1300, 6, { message: { toolCallId: 'call-d1', isError: false } }),
  ];

  return {
    times: {
      tA, tB, tC, tD,
      approvalAt: tA + 1700,
      call2At: tA + 1600,
      call3At: tA + 2100,
      questionAt: tB + 1200,
      pausedLastAt: tD + 1300,
      idleLastAt: tC + 1500,
    },
    initial: {
      'session-demo-0001': { dir: 'session-alpha', frames: [aFrame1, aFrame2, aFrame3] },
      'session-demo-0002': { dir: 'session-beta', frames: [bFrame1, bFrame2] },
      'session-demo-0003': { dir: 'session-gamma', frames: [cFrame1, cFrame2] },
      'session-demo-0004': { dir: 'session-delta', frames: [dFrame1] },
    },
    appendA: aAppend,
  };
}

function pad2(n) {
  return String(n).padStart(2, '0');
}
function todayKey(d = new Date()) {
  return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
}

function writeJson(file, value) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n', 'utf8');
}

function writeSessionFile(home, wsName, sessionId, fixture, fileBase) {
  const f = fixture.initial[sessionId];
  const dir = path.join(home, 'sessions', wsName, f.dir);
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, fileBase || 'session.v4.jsonl.zstd');
  const buf = Buffer.concat(f.frames.map(zstdFrame));
  fs.writeFileSync(file, buf);
  return file;
}

function buildHome(tmp, name, fixture, opts = {}) {
  const home = path.join(tmp, name);
  // 为了让断言能对照固定的事件时间，fixture 的时间基准与本函数使用同一个 now
  const { now } = opts;
  const usedFixture = fixture || buildFixture(now || Date.now());
  const wsTable = {
    'ws-acme': { path: WS.acme, title: 'Acme API' },
    'ws-notes': { path: WS.notes, title: 'Notes Web' },
    'ws-docs': { path: WS.docs, title: 'Docs Site' },
    'ws-legacy': { path: WS.legacy, title: 'Legacy CLI' },
  };
  writeJson(path.join(home, 'storages', 'workspace.json'), { tables: { workspaces: wsTable } });
  const day = todayKey(new Date(now || Date.now()));
  writeJson(path.join(home, 'storages', 'cost-meter', 'ledger.json'), {
    config: { currency: 'CNY', symbol: '¥', exchangeRate: 7.2 },
    days: { [day]: { cost: 2.5, sessions: [{ id: 'session-demo-0003', cost: 0.9 }] } },
  });
  const wsFor = { 'session-demo-0001': 'ws-acme', 'session-demo-0002': 'ws-notes', 'session-demo-0003': 'ws-docs', 'session-demo-0004': 'ws-legacy' };
  const files = {};
  for (const id of Object.keys(usedFixture.initial)) {
    files[id] = writeSessionFile(home, wsFor[id], id, usedFixture);
  }
  return { home, fixture: usedFixture, files };
}

// 假的 dsh-cost-meter 模块：只实现桥接动态加载契约（不包含真实价格表 / 插件源码）
function writeFakeCostMeter(libDir) {
  fs.mkdirSync(libDir, { recursive: true });
  writeJson(path.join(libDir, 'package.json'), { name: 'dsh-cost-meter-fake-for-tests', type: 'module' });
  fs.writeFileSync(
    path.join(libDir, 'backfill.js'),
    [
      '// Synthetic test double; not the real dsh-cost-meter.',
      'export function replaySessionRecords(rows, config, _opts, _flag) {',
      '  return { samples: rows.map((r) => ({ type: r.type, turn: r.data && r.data.turn })) };',
      '}',
      '',
    ].join('\n'),
    'utf8'
  );
  fs.writeFileSync(
    path.join(libDir, 'turn-cost.js'),
    [
      '// Synthetic test double; not the real dsh-cost-meter.',
      'export function costFromSamples(samples, config) {',
      "  const mode = process.env.FAKE_COST_MODE || 'split';",
      "  const cost = Number(process.env.FAKE_COST_TOTAL || 0.5);",
      "  const apiCost = Number(process.env.FAKE_COST_API || 0.2);",
      "  if (mode === 'legacy') return { cost };",
      "  const calls = mode === 'unpriced' ? [{ plan: true, priced: false }] : [{ plan: true, priced: true }, { plan: true, priced: true }];",
      '  return { cost, apiCost, calls, samples: samples.length };',
      '}',
      '',
    ].join('\n'),
    'utf8'
  );
  return libDir;
}

// ---------------------------------------------------------------------------
// 启动 / HTTP / 清理
// ---------------------------------------------------------------------------
function freePort() {
  return new Promise((resolve, reject) => {
    const s = net.createServer();
    s.unref();
    s.on('error', reject);
    s.listen(0, '127.0.0.1', () => {
      const p = s.address().port;
      s.close(() => resolve(p));
    });
  });
}

function request(port, method, urlPath) {
  return new Promise((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port, path: urlPath, method, timeout: 4000, headers: { connection: 'close' } },
      (res) => {
        let body = '';
        res.setEncoding('utf8');
        res.on('data', (c) => { body += c; });
        res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body }));
      }
    );
    req.on('timeout', () => req.destroy(new Error('HTTP timeout')));
    req.on('error', reject);
    req.end();
  });
}

function baseEnv(extra) {
  const env = { ...process.env };
  for (const k of [
    'ISLAND_BRIDGE_PORT', 'ISLAND_BRIDGE_HOST', 'ISLAND_BRIDGE_DEBUG', 'ISLAND_BRIDGE_HOSTNAME',
    'ISLAND_COST_METER_LIB', 'DSH_HOME', 'FAKE_COST_MODE', 'FAKE_COST_TOTAL', 'FAKE_COST_API',
  ]) {
    delete env[k];
  }
  return { ...env, ...extra };
}

function spawnBridge({ port, home, logPath, extraEnv = {} }) {
  fs.mkdirSync(path.dirname(logPath), { recursive: true });
  const out = fs.openSync(logPath, 'a');
  const err = fs.openSync(logPath, 'a');
  const env = baseEnv({
    ISLAND_BRIDGE_PORT: String(port),
    ISLAND_BRIDGE_HOST: '127.0.0.1',
    ISLAND_BRIDGE_HOSTNAME: 'demo-pc',
    DSH_HOME: home,
    ISLAND_COST_METER_LIB: '',
    ISLAND_BRIDGE_DEBUG: '0',
    ...extraEnv,
  });
  const child = spawn(process.execPath, [BRIDGE], {
    cwd: ROOT,
    env,
    stdio: ['ignore', out, err],
    windowsHide: true,
  });
  fs.closeSync(out);
  fs.closeSync(err);
  return child;
}

function readTail(file, max = 2400) {
  try {
    const s = fs.readFileSync(file, 'utf8');
    return s.length > max ? s.slice(-max) : s;
  } catch {
    return '(no log)';
  }
}

async function waitReady(port, child, logPath, timeoutMs = 9000) {
  const until = Date.now() + timeoutMs;
  let lastErr = null;
  while (Date.now() < until) {
    if (child.exitCode !== null) throw new Error(`bridge exited early code=${child.exitCode}\n${readTail(logPath)}`);
    try {
      const res = await request(port, 'GET', '/status');
      if (res.status === 200 && res.headers['content-type'] && res.headers['content-type'].includes('application/json')) {
        JSON.parse(res.body);
        return;
      }
      lastErr = new Error(`status=${res.status}`);
    } catch (e) {
      lastErr = e;
    }
    await sleep(100);
  }
  throw new Error(`bridge not ready after ${timeoutMs}ms: ${lastErr && lastErr.message}\n${readTail(logPath)}`);
}

async function stopBridge(child) {
  if (!child || child.exitCode !== null) return;
  try { child.kill(); } catch { /* ignore */ }
  await new Promise((resolve) => {
    let done = false;
    const finish = () => { if (!done) { done = true; resolve(); } };
    const t = setTimeout(() => {
      try { spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true }); } catch { /* ignore */ }
      finish();
    }, 1500);
    child.once('exit', () => { clearTimeout(t); finish(); });
  });
  await sleep(60);
}

async function waitForStatus(port, pred, timeoutMs = 8000) {
  const until = Date.now() + timeoutMs;
  let last = null;
  let lastErr = null;
  while (Date.now() < until) {
    try {
      const res = await request(port, 'GET', '/status');
      const snap = JSON.parse(res.body);
      last = snap;
      if (pred(snap)) return snap;
    } catch (e) {
      lastErr = e;
    }
    await sleep(150);
  }
  throw new Error(`condition not met in ${timeoutMs}ms; last=${last ? JSON.stringify({ counts: (last.agents || []).map((a) => a.counts) }) : 'n/a'} err=${lastErr && lastErr.message}`);
}

function byId(snap) {
  const out = {};
  for (const a of snap.agents || []) out[a.session_id] = a;
  return out;
}

// ---------------------------------------------------------------------------
// 场景 1：无 dsh-cost-meter；四会话 + 多帧 + 追加增量 + HTTP 行为 + 日志隐私
// ---------------------------------------------------------------------------
async function scenarioNoCost(tmp) {
  console.log('== 真实桥接：合成 DSH_HOME（无 dsh-cost-meter） ==');
  const now = Date.now();
  const fixture = buildFixture(now);
  const { home, files } = buildHome(tmp, 'home-nocost', fixture, { now });
  const port = await freePort();
  const logPath = path.join(tmp, 'bridge-nocost.log');
  const child = spawnBridge({ port, home, logPath, extraEnv: { ISLAND_BRIDGE_DEBUG: '1' } });
  try {
    await waitReady(port, child, logPath);
    const res = await request(port, 'GET', '/status');
    const snap = JSON.parse(res.body);
    const a = byId(snap);
    const t = fixture.times;

    ok('GET /status: 200 + application/json', res.status === 200 && /application\/json/.test(res.headers['content-type'] || ''));
    ok('Content-Type 使用 UTF-8', /charset=utf-8/i.test(res.headers['content-type'] || ''));
    eq('schema = 1', snap.schema, 1);
    ok('generated_at 接近当前时间', Number.isFinite(snap.generated_at) && Math.abs(Date.now() - snap.generated_at) < 60000);
    eq('host 支持 ISLAND_BRIDGE_HOSTNAME 覆盖（不泄露测试机主机名）', snap.host, 'demo-pc');
    eq('money 从 ledger 读取（CNY / ¥ / 7.2）', snap.money, { currency: 'CNY', symbol: '¥', exchange_rate: 7.2 });
    eq('4 个会话全部列出', snap.agents.length, 4);
    eq('按 last_event_at 降序：A, B, D, C', snap.agents.map((x) => x.session_id), ['session-demo-0001', 'session-demo-0002', 'session-demo-0004', 'session-demo-0003']);
    ok('每个 agent provider = dsh', snap.agents.every((x) => x.provider === 'dsh'));

    // --- 初始 3 帧：审批挂起 ---
    eq('A: state=running（有审批挂起）', a['session-demo-0001'].state, 'running');
    eq('A: title', a['session-demo-0001'].title, TITLE_A);
    eq('A: workspace 原路径', a['session-demo-0001'].workspace, WS.acme);
    eq('A: workspace_name 由 workspace.json 映射', a['session-demo-0001'].workspace_name, 'Acme API');
    eq('A: model / model_provider', [a['session-demo-0001'].model, a['session-demo-0001'].model_provider], ['deepseek-v4.1-flash', 'opencode-go']);
    eq('A: turn / step（初始）', [a['session-demo-0001'].turn, a['session-demo-0001'].step], [1, 2]);
    eq('A: counts（跨 3 帧累计）', a['session-demo-0001'].counts, { turns: 1, steps: 2, tools: 2 });
    eq('A: pending 为 approval（含 id/tool/detail/count/since）', a['session-demo-0001'].pending, {
      kind: 'approval', id: 'appr-1', since: t.approvalAt, tool: 'shell', detail: REASON_A, count: 1,
    });
    eq('A: current 为挂起工具调用（执行命令 / npm run deploy）', a['session-demo-0001'].current, {
      label: '执行命令', detail: 'npm run deploy', started_at: t.call2At,
    });
    eq('A: recent 最新在前且状态正确（call-a2 running, call-a1 succeeded）',
      a['session-demo-0001'].recent.map((r) => [r.label, r.state, r.detail]),
      [['执行命令', 'running', 'npm run deploy'], ['写入文件', 'succeeded', 'notes.md']]);
    eq('A: 无 cost-meter → turn_cost / turn_plan_cost 均为 null', [
      a['session-demo-0001'].turn_cost, a['session-demo-0001'].turn_cost_usd,
      a['session-demo-0001'].turn_plan_cost, a['session-demo-0001'].turn_plan_cost_usd,
      a['session-demo-0001'].turn_plan_priced,
    ], [null, null, null, null, false]);
    eq('A: cost_day_total 仍由 ledger 得出（2.5 USD × 7.2）', [
      a['session-demo-0001'].cost_day_total, a['session-demo-0001'].cost_day_total_usd,
    ], [18, 2.5]);

    // --- B：ask_user_question → question ---
    eq('B: state=running（挂起提问）', a['session-demo-0002'].state, 'running');
    eq('B: title / workspace_name / provider', [
      a['session-demo-0002'].title, a['session-demo-0002'].workspace_name, a['session-demo-0002'].model_provider,
    ], [TITLE_B, 'Notes Web', 'deepseek-account']);
    eq('B: counts', a['session-demo-0002'].counts, { turns: 1, steps: 1, tools: 1 });
    eq('B: pending 为 question', a['session-demo-0002'].pending, {
      kind: 'question', id: 'call-b1', since: t.questionAt, tool: 'ask_user_question', detail: QUESTION_B, count: 1,
    });
    eq('B: current 为等待回答', a['session-demo-0002'].current, {
      label: '等待你的回答', detail: QUESTION_B, started_at: t.questionAt,
    });
    eq('B: recent[0]', [a['session-demo-0002'].recent[0].label, a['session-demo-0002'].recent[0].state],
      ['等待你的回答', 'running']);

    // --- C：idle ---
    eq('C: state=idle（turn/end 已收尾）', a['session-demo-0003'].state, 'idle');
    eq('C: title / workspace_name', [a['session-demo-0003'].title, a['session-demo-0003'].workspace_name], [TITLE_C, 'Docs Site']);
    eq('C: pending=null', a['session-demo-0003'].pending, null);
    eq('C: current 为空闲', a['session-demo-0003'].current, { label: '空闲', detail: '', started_at: t.idleLastAt });
    eq('C: counts', a['session-demo-0003'].counts, { turns: 1, steps: 1, tools: 1 });
    eq('C: recent[0] 已成功', [a['session-demo-0003'].recent[0].label, a['session-demo-0003'].recent[0].state], ['读取文件', 'succeeded']);

    // --- D：paused ---
    eq('D: state=paused（15 分钟无事件且本轮未收尾）', a['session-demo-0004'].state, 'paused');
    eq('D: title / workspace_name', [a['session-demo-0004'].title, a['session-demo-0004'].workspace_name], [TITLE_D, 'Legacy CLI']);
    eq('D: pending=null', a['session-demo-0004'].pending, null);
    eq('D: current 为会话中断', a['session-demo-0004'].current, { label: '会话中断', detail: 'DSH 可能已退出', started_at: t.pausedLastAt });
    eq('D: counts', a['session-demo-0004'].counts, { turns: 1, steps: 1, tools: 1 });
    ok('D: 最后事件时间早于 15 分钟阈值', Date.now() - a['session-demo-0004'].last_event_at > 15 * MIN);

    // --- 多帧 + 增量追加：改写 A 文件（3 帧 → 4 帧） ---
    const aFile = files['session-demo-0001'];
    const beforeBuf = fs.readFileSync(aFile);
    eq('多帧夹具：A 初始日志含 3 个 zstd 帧', countZstdFrames(beforeBuf), 3);
    fs.appendFileSync(aFile, zstdFrame(fixture.appendA));
    const afterBuf = fs.readFileSync(aFile);
    eq('增量追加后 A 含 4 个 zstd 帧', countZstdFrames(afterBuf), 4);

    const snap2 = await waitForStatus(port, (s) => {
      const x = byId(s)['session-demo-0001'];
      return x && x.counts.tools === 3 && x.counts.steps === 3;
    });
    const a2 = byId(snap2)['session-demo-0001'];
    eq('增量：A counts 更新为 turns1 / steps3 / tools3', a2.counts, { turns: 1, steps: 3, tools: 3 });
    eq('增量：A step 更新为 3', a2.step, 3);
    eq('增量：approval/decided + tool/result 清除审批 → pending=null', a2.pending, null);
    eq('增量：A 仍有挂起工具调用（read）→ running；current 切到读取文件 README.md', [a2.state, a2.current], [
      'running', { label: '读取文件', detail: 'README.md', started_at: t.call3At },
    ]);
    eq('增量：recent 状态更新（call-a3 running / call-a2 succeeded / call-a1 succeeded）',
      a2.recent.map((r) => [r.label, r.state, r.detail]),
      [['读取文件', 'running', 'README.md'], ['执行命令', 'succeeded', 'npm run deploy'], ['写入文件', 'succeeded', 'notes.md']]);
    const b2 = byId(snap2)['session-demo-0002'];
    eq('增量：未改动的会话保持原值（B 仍 question）', [b2.state, b2.counts.tools, b2.pending.kind], ['running', 1, 'question']);

    // --- HTTP 其它行为 ---
    const root = await request(port, 'GET', '/');
    ok('GET / 返回纯文本说明（200）', root.status === 200 && /text\/plain/.test(root.headers['content-type'] || '') && root.body.includes('Windows Island'));
    const other = await request(port, 'GET', '/anything');
    ok('GET 其它路径也返回只读提示（200 text/plain，与旧桥接一致）', other.status === 200 && /text\/plain/.test(other.headers['content-type'] || ''));
    const post = await request(port, 'POST', '/status');
    ok('POST /status → 405 GET only', post.status === 405 && post.body.trim() === 'GET only');
    const head = await request(port, 'HEAD', '/status');
    ok('HEAD /status → 200 且无正文', head.status === 200 && head.body === '' && Number(head.headers['content-length']) > 0);
  } finally {
    await stopBridge(child);
  }

  const log = fs.readFileSync(logPath, 'utf8');
  ok('启动日志含新桥接名称 / 实际地址', log.includes('Windows Island') && log.includes('已启动'));
  ok('调试日志输出刷新摘要（agents=4）', /agents=4\b/.test(log));
  ok('调试日志不打印任务标题 / 提问 / 审批内容（只输出状态与计数）', !log.includes('合成任务') && !log.includes(QUESTION_B) && !log.includes(REASON_A));
}

// ---------------------------------------------------------------------------
// 场景 2：插件放在 DSH_HOME/profiles/...（自动发现），新版拆分（Plan 等值可展示）
// ---------------------------------------------------------------------------
async function scenarioCostAuto(tmp) {
  console.log('== 真实桥接：自动发现合成 dsh-cost-meter（新版 Plan/API 拆分） ==');
  const now = Date.now();
  const fixture = buildFixture(now);
  const { home } = buildHome(tmp, 'home-cost-auto', fixture, { now });
  const lib = writeFakeCostMeter(path.join(home, 'profiles', 'demo', 'node_modules', 'dsh-cost-meter', 'lib'));
  const port = await freePort();
  const logPath = path.join(tmp, 'bridge-cost-auto.log');
  const child = spawnBridge({ port, home, logPath, extraEnv: { FAKE_COST_MODE: 'split' } });
  try {
    await waitReady(port, child, logPath);
    const snap = JSON.parse((await request(port, 'GET', '/status')).body);
    const c = byId(snap)['session-demo-0003'];
    eq('自动发现路径被加载', snap.agents.length, 4);
    eq('turn_cost 折算展示币种：0.5 USD × 7.2 = 3.6', c.turn_cost, 3.6);
    eq('turn_cost_usd 保留原始 USD', c.turn_cost_usd, 0.5);
    eq('turn_plan_cost 折算展示币种：0.3 × 7.2 = 2.16', c.turn_plan_cost, 2.16);
    eq('turn_plan_cost_usd = cost - apiCost = 0.3', c.turn_plan_cost_usd, 0.3);
    eq('turn_plan_priced=true（Plan 调用全部核价）', c.turn_plan_priced, true);
    eq('idle 时保留收尾轮花费（上轮）', c.state, 'idle');
    eq('花费字段为数字类型', typeof c.turn_cost === 'number' && typeof c.turn_plan_cost === 'number', true);
    const log = fs.readFileSync(logPath, 'utf8');
    ok('日志记录已加载插件 lib', log.includes('[cost] 已加载 dsh-cost-meter：') && log.includes(lib));
  } finally {
    await stopBridge(child);
  }
}

// ---------------------------------------------------------------------------
// 场景 3：ISLAND_COST_METER_LIB 环境变量 + 旧版插件无拆分 → plan 字段 null / false
// ---------------------------------------------------------------------------
async function scenarioCostLegacy(tmp) {
  console.log('== 真实桥接：ISLAND_COST_METER_LIB + 旧版插件（无 Plan 拆分） ==');
  const now = Date.now();
  const fixture = buildFixture(now);
  const { home } = buildHome(tmp, 'home-cost-legacy', fixture, { now });
  const customLib = writeFakeCostMeter(path.join(tmp, 'custom-cost-meter', 'lib'));
  const port = await freePort();
  const logPath = path.join(tmp, 'bridge-cost-legacy.log');
  const child = spawnBridge({
    port, home, logPath,
    extraEnv: { ISLAND_COST_METER_LIB: customLib, FAKE_COST_MODE: 'legacy' },
  });
  try {
    await waitReady(port, child, logPath);
    const snap = JSON.parse((await request(port, 'GET', '/status')).body);
    const c = byId(snap)['session-demo-0003'];
    eq('legacy: turn_cost 仍可用（3.6）', c.turn_cost, 3.6);
    eq('legacy: turn_cost_usd = 0.5', c.turn_cost_usd, 0.5);
    eq('legacy: turn_plan_cost / usd 为 null', [c.turn_plan_cost, c.turn_plan_cost_usd], [null, null]);
    eq('legacy: turn_plan_priced=false', c.turn_plan_priced, false);
    ok('legacy: 日志显示从 ISLAND_COST_METER_LIB 指定目录加载', fs.readFileSync(logPath, 'utf8').includes(customLib));
  } finally {
    await stopBridge(child);
  }
}

// ---------------------------------------------------------------------------
// 场景 4：找不到 profiles / 自定义 lib → 仍可用；坏插件降级不崩
// ---------------------------------------------------------------------------
async function scenarioBrokenCostMeter(tmp) {
  console.log('== 真实桥接：dsh-cost-meter 加载失败时降级 ==');
  const now = Date.now();
  const fixture = buildFixture(now);
  const { home } = buildHome(tmp, 'home-cost-broken', fixture, { now });
  const lib = path.join(home, 'profiles', 'broken', 'node_modules', 'dsh-cost-meter', 'lib');
  fs.mkdirSync(lib, { recursive: true });
  writeJson(path.join(lib, 'package.json'), { name: 'broken-cost-meter-for-tests', type: 'module' });
  fs.writeFileSync(path.join(lib, 'turn-cost.js'), 'export function costFromSamples() { throw new Error("synthetic cost failure"); }\n', 'utf8');
  fs.writeFileSync(path.join(lib, 'backfill.js'), 'export function replaySessionRecords() { return { samples: [] }; }\n', 'utf8');
  const port = await freePort();
  const logPath = path.join(tmp, 'bridge-cost-broken.log');
  const child = spawnBridge({ port, home, logPath });
  try {
    await waitReady(port, child, logPath);
    const snap = JSON.parse((await request(port, 'GET', '/status')).body);
    const c = byId(snap)['session-demo-0003'];
    eq('坏插件：桥接仍列出 4 个会话', snap.agents.length, 4);
    eq('坏插件：计价抛错被吞掉 → 花费为 null / false', [c.turn_cost, c.turn_cost_usd, c.turn_plan_cost, c.turn_plan_cost_usd, c.turn_plan_priced], [null, null, null, null, false]);
    eq('坏插件：其它字段照常（state/counts）', [c.state, c.counts], ['idle', { turns: 1, steps: 1, tools: 1 }]);
    eq('坏插件：当天总额仍来自 ledger', c.cost_day_total, 18);
  } finally {
    await stopBridge(child);
  }
}

async function main() {
  fs.mkdirSync(OBJ_DIR, { recursive: true });
  const tmp = fs.mkdtempSync(path.join(OBJ_DIR, 'bridge-test-'));
  try {
    await scenarioNoCost(tmp);
    await scenarioCostAuto(tmp);
    await scenarioCostLegacy(tmp);
    await scenarioBrokenCostMeter(tmp);
  } catch (e) {
    failures++;
    console.error('bridge tests crashed:', e && e.stack ? e.stack : e);
  } finally {
    try { fs.rmSync(tmp, { recursive: true, force: true }); } catch { /* ignore */ }
  }
  console.log('');
  if (failures) {
    console.error(`FAILED: ${failures}/${total} 项未通过`);
    process.exit(1);
  }
  console.log(`bridge tests passed (${total} checks)`);
}

main();
