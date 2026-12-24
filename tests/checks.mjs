#!/usr/bin/env node
// checks.mjs — 零依赖自检：fixture 协议字段 / 场景覆盖 / 隐私模式 + 示例 mock 桥接联调
//
// 用法: node tests/checks.mjs
// 适合 CI（windows-latest 自带 Node）和本地提交前快速检查；不需要构建应用、不访问外网。
//
// 覆盖：
// 1. tests/fixtures/*.json 可解析，顶层与 agent 必填字段类型正确；
// 2. idle / multi / pending / question 四个场景各有对应状态（全 idle / 多运行 / 待审批 / 待回答）；
// 3. 花费字段自洽：turn_plan_priced=true 时必须同时有 turn_plan_cost 与 turn_plan_cost_usd；
// 4. fixtures 不含真实机器路径 / 私人标识 / 凭据形态（防回归：测试数据必须保持合成）；
// 5. 进程内加载 examples/mock-bridge.mjs（随机端口）→ GET /status、POST /poke、404 → 数据可解析且时间戳已平移。
//    （不 spawn 子进程：受限沙箱里 Node 子进程管道可能被拒绝，所以直接在进程内起服务。）

import fs from 'node:fs';
import path from 'node:path';
import http from 'node:http';
import { fileURLToPath } from 'node:url';
import { createMockServer, loadSnapshot, SCENARIOS } from '../examples/mock-bridge.mjs';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const FIXTURE_DIR = path.join(ROOT, 'tests', 'fixtures');

let failures = 0;
let total = 0;

function ok(name, cond, detail) {
  total++;
  if (cond) {
    console.log('  ok   ' + name);
  } else {
    failures++;
    console.error('  FAIL ' + name + (detail ? ' — ' + detail : ''));
  }
}

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
const isStr = (v) => typeof v === 'string' && v.length > 0;

// ---------- 1. 数据与场景 ----------
// 只使用通用模式（不把任何真实的姓名 / 学号 / 邮箱 / 主机名写进公开仓库的"黑名单"）：
const PRIVATE_PATTERNS = [
  /[A-Za-z]:\\(?!demo\\)/i, // 合成 fixtures 只允许 X:\demo\… 形式的绝对路径
  /(?:^|[\s"'`])~[\\/]/, // 家目录 ~/…
  /\/(?:Users|home)\/[^/\s]+/i, // 类 Unix 用户目录
  /wxid[_-][a-z0-9]{3,}/i, // 微信账号 ID 形态
  /[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/, // 邮箱地址
  /(?:ghp_|github_pat_|sk-)[A-Za-z0-9]{8,}/, // 疑似 Token / API Key
  /\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b/, // MAC 地址
];

/** 取出 JSON 中所有字符串值（按解码后的原文扫描，路径不会带 JSON 转义反斜杠）。 */
function collectStrings(value, out = []) {
  if (typeof value === 'string') out.push(value);
  else if (Array.isArray(value)) for (const v of value) collectStrings(v, out);
  else if (value && typeof value === 'object') for (const v of Object.values(value)) collectStrings(v, out);
  return out;
}

function validateFixture(name, snap, scenario) {
  const problems = [];
  const need = (cond, msg) => {
    if (!cond) problems.push(msg);
  };
  need(!!snap && typeof snap === 'object', '顶层不是对象');
  if (!snap || typeof snap !== 'object') return reportValidate(name, problems);
  need(snap.schema === 1, 'schema !== 1');
  need(isNum(snap.generated_at) && snap.generated_at > 1e12, 'generated_at 不是毫秒时间戳');
  need(isStr(snap.host) && snap.host === 'demo-pc', 'host 应为合成标识 demo-pc');
  need(
    !!snap.money && isStr(snap.money.currency) && isStr(snap.money.symbol) && isNum(snap.money.exchange_rate),
    'money 缺 currency/symbol/exchange_rate'
  );
  need(Array.isArray(snap.agents) && snap.agents.length > 0, 'agents 不是非空数组');
  for (const [i, a] of (snap.agents || []).entries()) {
    const p = `agents[${i}]`;
    for (const key of ['provider', 'session_id', 'workspace', 'workspace_name', 'title', 'state', 'model']) {
      if (!isStr(a[key])) problems.push(`${p}.${key} 非空字符串不成立`);
    }
    if (!['running', 'idle', 'paused'].includes(a.state)) problems.push(`${p}.state 非法: ${a.state}`);
    if (!Number.isInteger(a.turn) || a.turn < 0 || !Number.isInteger(a.step) || a.step < 0) problems.push(`${p}.turn/step 非负整数不成立`);
    if (![a.turn_started_at, a.step_started_at, a.last_event_at].every(isNum)) problems.push(`${p} 时间戳字段缺失`);
    if (!a.counts || !['turns', 'steps', 'tools'].every((k) => Number.isInteger(a.counts[k]))) problems.push(`${p}.counts 缺 turns/steps/tools`);
    if (!a.current || typeof a.current.label !== 'string' || !isNum(a.current.started_at)) problems.push(`${p}.current 缺 label/started_at`);
    if (!Array.isArray(a.recent)) problems.push(`${p}.recent 不是数组`);
    for (const [j, r] of (a.recent || []).entries()) {
      if (!isStr(r.label) || !isStr(r.state) || !isNum(r.at)) problems.push(`${p}.recent[${j}] 缺 label/state/at`);
    }
    if (a.pending != null) {
      if (!['approval', 'question'].includes(a.pending.kind)) problems.push(`${p}.pending.kind 非法: ${a.pending.kind}`);
      if (!isStr(a.pending.id) || !isNum(a.pending.since) || !isStr(a.pending.tool) || typeof a.pending.detail !== 'string') {
        problems.push(`${p}.pending 缺 id/since/tool/detail`);
      }
      if (!Number.isInteger(a.pending.count)) problems.push(`${p}.pending.count 非整数`);
    }
    if (a.turn_plan_priced === true && !(isNum(a.turn_plan_cost) && isNum(a.turn_plan_cost_usd))) {
      problems.push(`${p} priced=true 但缺 turn_plan_cost / turn_plan_cost_usd`);
    }
    if (a.turn_plan_cost != null && !isNum(a.turn_plan_cost)) problems.push(`${p}.turn_plan_cost 非数字`);
    if (a.turn_cost != null && !isNum(a.turn_cost)) problems.push(`${p}.turn_cost 非数字`);
    if (a.model_provider != null) {
      if (!isStr(a.model_provider)) problems.push(`${p}.model_provider 非字符串`);
      else if (!a.model_provider.toLowerCase().startsWith('deepseek') && a.turn_plan_priced === true) {
        problems.push(`${p} 外部模型不应声明 priced Plan 等值`);
      }
    }
  }
  const agents = snap.agents || [];
  if (scenario === 'idle') {
    need(agents.every((a) => a.state === 'idle' && a.pending == null), 'idle 场景应全部 idle 且无 pending');
  } else if (scenario === 'multi') {
    need(agents.filter((a) => a.state === 'running').length >= 3, 'multi 场景应有 ≥3 个运行中 agent');
    need(agents.some((a) => a.turn_plan_priced === true && isNum(a.turn_plan_cost) && isNum(a.turn_plan_cost_usd)), 'multi 缺已核价 Plan 等值样例');
    need(agents.some((a) => a.model_provider && !a.model_provider.toLowerCase().startsWith('deepseek')), 'multi 缺外部模型样例');
    need(
      agents.some((a) => a.model_provider && a.model_provider.toLowerCase().startsWith('deepseek') && a.turn_plan_priced !== true && isNum(a.turn_cost)),
      'multi 缺官方按量样例'
    );
  } else if (scenario === 'pending') {
    need(agents.some((a) => a.pending && a.pending.kind === 'approval' && a.state === 'running'), 'pending 场景缺待审批 agent');
  } else if (scenario === 'question') {
    need(agents.some((a) => a.pending && a.pending.kind === 'question' && a.state === 'running'), 'question 场景缺待回答 agent');
  }
  reportValidate(name, problems);
}

function reportValidate(name, problems) {
  ok(`${name}: schema / 字段 / 场景约束`, problems.length === 0, problems.slice(0, 6).join('; '));
}

// ---------- 2. mock-bridge（进程内） ----------
function request(method, url, body) {
  return new Promise((resolve, reject) => {
    const req = http.request(
      url,
      { method, headers: body ? { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(body) } : {} },
      (res) => {
        let data = '';
        res.setEncoding('utf8');
        res.on('data', (c) => (data += c));
        res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: data }));
      }
    );
    req.on('error', reject);
    req.setTimeout(5000, () => req.destroy(new Error('request timeout')));
    if (body) req.write(body);
    req.end();
  });
}

function listen(server) {
  return new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => resolve(server.address().port));
  });
}

function close(server) {
  return new Promise((resolve) => server.close(() => resolve()));
}

async function mockChecks() {
  for (const scenario of SCENARIOS) {
    const server = createMockServer({ scenario, delay: 0 });
    let port;
    try {
      port = await listen(server);
    } catch (e) {
      ok(`mock-bridge 监听 127.0.0.1（${scenario}）`, false, e.message);
      continue;
    }
    const base = `http://127.0.0.1:${port}`;
    try {
      const t0 = Date.now();
      const res = await request('GET', base + '/status');
      let snap = null;
      try {
        snap = JSON.parse(res.body);
      } catch (e) {
        /* 下面统一报错 */
      }
      ok(
        `mock /status（${scenario}）返回 200 JSON`,
        res.status === 200 && /application\/json/.test(res.headers['content-type'] || '') && !!snap,
        `status=${res.status} ct=${res.headers['content-type']}`
      );
      if (snap) {
        validateFixture(`mock/${scenario}`, snap, scenario);
        ok(
          `mock /status（${scenario}）时间戳平移到当前时刻`,
          Math.abs(snap.generated_at - t0) < 5000,
          `generated_at=${snap.generated_at} t0=${t0}`
        );
      }
      if (scenario === 'multi') {
        const age = snap && snap.agents && snap.agents[0] ? Date.now() - snap.agents[0].turn_started_at : NaN;
        ok('mock 保留相对时间（turn_started_at 约 92 秒前）', age >= 90000 && age <= 101000, String(age));
        const root = await request('GET', base + '/');
        ok('GET / 返回说明文本', root.status === 200 && /mock bridge/i.test(root.body));
        const poke = await request('POST', base + '/poke', '{}');
        let pj = null;
        try {
          pj = JSON.parse(poke.body);
        } catch {
          /* 下面统一报错 */
        }
        ok('POST /poke 返回 {ok:true, at}', poke.status === 200 && !!pj && pj.ok === true && isNum(pj.at));
        const missing = await request('GET', base + '/nope');
        ok('未知路径返回 404', missing.status === 404);
        const headRes = await request('HEAD', base + '/status');
        ok('HEAD /status 返回 200 且无 body', headRes.status === 200 && headRes.body === '', `status=${headRes.status}`);
        const sn = loadSnapshot('multi');
        ok('loadSnapshot 可单独调用', !!sn && sn.host === 'demo-pc');
      }
    } catch (e) {
      ok(`mock-bridge 联调（${scenario}）`, false, e && e.message ? e.message : String(e));
    } finally {
      await close(server);
    }
  }
}

async function main() {
  console.log('== fixtures ==');
  for (const scenario of SCENARIOS) {
    const name = scenario + '.json';
    const file = path.join(FIXTURE_DIR, name);
    const exists = fs.existsSync(file);
    ok(`${name} 存在`, exists);
    if (!exists) continue;
    const text = fs.readFileSync(file, 'utf8');
    let snap;
    try {
      snap = JSON.parse(text);
      ok(`${name}: 合法 JSON`, true);
    } catch (e) {
      ok(`${name}: 合法 JSON`, false, e.message);
      continue;
    }
    const decoded = collectStrings(snap).join('\n');
    const privateHits = PRIVATE_PATTERNS.filter((re) => re.test(decoded));
    ok(
      `${name}: 不含真实路径 / 私人标识 / 凭据形态（仅合成数据）`,
      privateHits.length === 0,
      privateHits.map(String).join(', ')
    );
    validateFixture(name, snap, scenario);
  }

  console.log('== mock-bridge（进程内） ==');
  await mockChecks();

  console.log('');
  if (failures) {
    console.error(`FAILED: ${failures}/${total} 项未通过`);
    process.exit(1);
  }
  console.log(`all checks passed (${total} checks)`);
}

main().catch((e) => {
  console.error('checks crashed:', e && e.stack ? e.stack : e);
  process.exit(1);
});
