// Windows Island · DSH 工作进度桥接
// 作用：把 DSH（DeepSeek Harness）本机会话日志解析成一份 JSON，供 Windows Island 通过
//      http://127.0.0.1:8787/status 只读访问；任何本地 HTTP 客户端也可以直接读该接口。
//
// 只读：本脚本不写 DSH 的任何文件，只读 %USERPROFILE%\.dsh 下的会话日志和花费账本。
// 零依赖：只用 Node 内置模块（需要 Node >= 22.15 的 zlib zstd 支持；推荐 Node 24 LTS）。
//
// 环境变量（都可选）：
//   ISLAND_BRIDGE_PORT    监听端口，默认 8787（改端口时客户端也要设 ISLAND_BRIDGE_URL）
//   ISLAND_BRIDGE_HOST    监听地址，默认 127.0.0.1（仅回环；不建议改）
//   DSH_HOME              DSH 配置目录，默认 %USERPROFILE%\.dsh
//   ISLAND_BRIDGE_DEBUG   设为 1 时输出每次刷新的会话摘要（不含任务标题，仅状态/步数）
//   ISLAND_BRIDGE_HOSTNAME 覆盖 /status 的 host 字段（默认 os.hostname()；客户端当前不显示）
//   ISLAND_COST_METER_LIB dsh-cost-meter 的 lib 目录（默认在 <DSH_HOME>/profiles/*/node_modules 下自动找）
//
// 「本轮花费」：复用 DSH 花费插件的同一套算法（dsh-cost-meter 的 replaySessionRecords +
// costFromSamples），从本轮 assistant/message 的 usage 现算，保证与 DSH 侧栏口径一致。
// dsh-cost-meter 支持 Plan/API 双轨后，额外给出本轮的 Plan 等值部分（不把订阅用量当现金）。

import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';
import http from 'node:http';
import { pathToFileURL } from 'node:url';

const PORT = Number(process.env.ISLAND_BRIDGE_PORT || 8787);
const HOST = process.env.ISLAND_BRIDGE_HOST || '127.0.0.1';
const DSH_HOME = process.env.DSH_HOME || path.join(os.homedir(), '.dsh');
const DEBUG = process.env.ISLAND_BRIDGE_DEBUG === '1';
const HOSTNAME = process.env.ISLAND_BRIDGE_HOSTNAME || os.hostname();

const POLL_MS = 2000;                 // 日志轮询间隔
const SESSION_TTL_MS = 24 * 3600e3;   // 只列出最近 24 小时有活动的会话
const RUNNING_TTL_MS = 900e3;         // 最后事件在 15 分钟内视为运行中（长命令/长思考可能好几分钟）
                                     // 另有「有工具在飞」时无条件视为运行中，见 stateOf
const MAX_AGENTS = 6;                 // 返回给插件的会话上限
const MAX_RECENT = 4;                 // 每个会话的最近动作条数

const sessionsRoot = path.join(DSH_HOME, 'sessions');
const ledgerPath = path.join(DSH_HOME, 'storages', 'cost-meter', 'ledger.json');
const workspacePath = path.join(DSH_HOME, 'storages', 'workspace.json');

// ---------------------------------------------------------------------------
// 加载 dsh-cost-meter 的计价函数（与 DSH 自身「本轮花费」同一实现）。
// 找不到插件时插件仍可用，只是「本轮花费」显示未知。
// ---------------------------------------------------------------------------
function findCostMeterLib() {
  const candidates = [];
  const fromEnv = process.env.ISLAND_COST_METER_LIB;
  if (fromEnv) candidates.push(fromEnv);
  try {
    const profiles = fs.readdirSync(path.join(DSH_HOME, 'profiles'), { withFileTypes: true });
    for (const p of profiles) {
      if (!p.isDirectory()) continue;
      candidates.push(path.join(DSH_HOME, 'profiles', p.name, 'node_modules', 'dsh-cost-meter', 'lib'));
    }
  } catch { /* 没有 profiles 目录 */ }
  return candidates.find((dir) => {
    try { return fs.existsSync(path.join(dir, 'turn-cost.js')); } catch { return false; }
  }) || '';
}

let costMods = null;   // { replay, cost }
async function loadCostMeter() {
  const dir = findCostMeterLib();
  if (!dir) {
    console.warn('[cost] 未找到 dsh-cost-meter，本轮花费将显示未知');
    return null;
  }
  try {
    let base = pathToFileURL(dir).href;
    if (!base.endsWith('/')) base += '/';
    const backfill = await import(base + 'backfill.js');
    const turn = await import(base + 'turn-cost.js');
    if (typeof backfill.replaySessionRecords !== 'function' || typeof turn.costFromSamples !== 'function') {
      throw new Error('缺少 replaySessionRecords / costFromSamples');
    }
    costMods = { replay: backfill.replaySessionRecords, cost: turn.costFromSamples };
    console.log(`[cost] 已加载 dsh-cost-meter：${dir}`);
    return costMods;
  } catch (err) {
    console.warn('[cost] 加载 dsh-cost-meter 失败：' + (err && err.message));
    return null;
  }
}

// ---------------------------------------------------------------------------
// zstd 多帧切割：会话日志是「每追加一段就压一帧」的拼接文件，zstdDecompressSync
// 只解第一帧，所以先按帧头/块头走一遍边界，再逐帧解压。
// ---------------------------------------------------------------------------
function frameEnd(buf, offStart) {
  let off = offStart + 4;
  if (off + 1 > buf.length) return -1;
  const fhd = buf[off++];
  const fcsFlag = fhd >> 6;
  const single = (fhd >> 5) & 1;
  const checksum = (fhd >> 2) & 1;
  const dictFlag = fhd & 3;
  if (!single) {
    if (off + 1 > buf.length) return -1;
    off += 1;
  }
  off += [0, 1, 2, 4][dictFlag];
  off += fcsFlag === 0 && single ? 1 : [0, 2, 4, 8][fcsFlag];
  for (;;) {
    if (off + 3 > buf.length) return -1;
    const bh = buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16);
    off += 3;
    const last = bh & 1;
    const btype = (bh >> 1) & 3;
    const bsize = bh >>> 3;
    off += btype === 1 ? 1 : bsize;
    if (off > buf.length) return -1;
    if (last) break;
  }
  if (checksum) off += 4;
  return off > buf.length ? -1 : off;
}

function splitFrames(buf) {
  const frames = [];
  let off = 0;
  while (off + 4 <= buf.length) {
    if (buf.readUInt32LE(off) !== 0xfd2fb528) break;
    const end = frameEnd(buf, off);
    if (end < 0) break;              // 尾帧还没写完，留到下次
    frames.push({ start: off, end });
    off = end;
  }
  return frames;
}

// ---------------------------------------------------------------------------
// 会话状态累加器：增量解析，避免每次重解整段文本。
// ---------------------------------------------------------------------------
function newAcc() {
  return {
    sessionId: null,
    workspace: '',
    title: '',
    provider: '',
    model: '',
    turn: 0,
    step: 0,
    turnStartedAt: 0,
    stepStartedAt: 0,
    turnEndedAt: 0,
    lastEventAt: 0,
    lastEventType: '',
    assistantAt: 0,
    counts: { turns: 0, steps: 0, tools: 0 },
    pending: new Map(),   // callId -> { name, detail, at }
    approvals: new Map(), // approvalId -> { toolName, reason, at }（发起但还没被决定）
    recent: [],           // 倒序存放最近动作
    sessionRow: null,     // 本轮花费样本：会话头
    headerRow: null,      // 本轮花费样本：最近一次 request/header（决定 provider/model）
    turnRows: [],         // 本轮花费样本：本轮内带 usage 的事件
    turnCostCache: null,  // { key, value } 缓存，避免每 2 秒重算
  };
}

const TOOL_LABELS = {
  read: '读取文件', write: '写入文件', edit: '编辑文件', grep: '搜索内容', glob: '查找文件',
  pwsh: '执行命令', subagent: '派生子代理', subagent_fork: '派生子代理', task_output: '读取任务输出',
  web_fetch: '抓取网页', web_search: '联网搜索', present: '展示文件', todo_write: '更新计划',
  ask_user_question: '等待你的回答', team_task_create: '创建团队任务', job_output: '读取后台任务',
  job_list: '查看后台任务', job_kill: '结束后台任务', skill: '加载技能', workflow: '运行工作流',
};

function clip(text, max) {
  const s = String(text == null ? '' : text).replace(/\s+/g, ' ').trim();
  return s.length > max ? s.slice(0, max - 1) + '…' : s;
}

function summarizeArgs(name, raw) {
  let args = raw;
  if (typeof raw === 'string') {
    try { args = JSON.parse(raw); } catch { return clip(raw, 70); }
  }
  if (!args || typeof args !== 'object') return '';
  const pick = (...keys) => {
    for (const k of keys) {
      const v = args[k];
      if (typeof v === 'string' && v.trim()) return v;
    }
    return '';
  };
  switch (name) {
    case 'read':
    case 'write':
    case 'edit':
      return clip(path.basename(pick('file_path', 'path')), 60);
    case 'grep':
      return clip(pick('pattern') + (pick('path') ? ' · ' + path.basename(pick('path')) : ''), 70);
    case 'glob':
      return clip(pick('pattern'), 60);
    case 'pwsh':
      return clip(pick('command'), 70);
    case 'web_fetch':
      return clip(pick('url'), 70);
    case 'web_search':
      return clip(pick('queries', 'query'), 70);
    case 'ask_user_question': {
      const qs = Array.isArray(args.questions) ? args.questions : [];
      const first = qs[0] || {};
      const text = typeof first.question === 'string' ? first.question : '';
      return clip(text || '等待你的回答', 80);
    }
    case 'subagent':
    case 'subagent_fork':
      return clip(pick('description', 'prompt'), 60);
    case 'skill':
      return clip(pick('name'), 40);
    default: {
      const first = Object.values(args).find((v) => typeof v === 'string' && v.trim());
      return first ? clip(first, 60) : '';
    }
  }
}

function pushRecent(acc, entry) {
  acc.recent.unshift(entry);
  if (acc.recent.length > MAX_RECENT) acc.recent.length = MAX_RECENT;
}

function applyEvent(acc, ev) {
  const t = ev.time || 0;
  if (t > acc.lastEventAt) {
    acc.lastEventAt = t;
    acc.lastEventType = ev.type;
  }
  const d = ev.data || {};
  switch (ev.type) {
    case 'session':
      // 会话头事件的字段在顶层，不在 data 里
      acc.sessionId = ev.id || acc.sessionId;
      acc.workspace = ev.cwd || acc.workspace;
      acc.sessionRow = { type: 'session', id: ev.id, createdAt: ev.createdAt };
      break;
    case 'session/title':
      if (d.title) acc.title = clip(d.title, 40);
      break;
    case 'turn/start':
      acc.turn = d.turn || acc.turn + 1;
      acc.turnStartedAt = t;
      acc.turnEndedAt = 0;
      acc.counts.turns += 1;
      acc.pending.clear();
      acc.approvals.clear();
      // 新一轮：只保留本轮的花费样本
      acc.turnRows = [{ type: 'turn/start', seq: ev.seq, time: t, data: { turn: acc.turn } }];
      acc.turnCostCache = null;
      break;
    case 'turn/end':
      acc.turnEndedAt = t;
      acc.pending.clear();
      acc.approvals.clear();
      acc.turnRows.push({ type: 'turn/end', seq: ev.seq, time: t, data: { turn: d.turn || acc.turn } });
      break;
    case 'approval/asked':
      // DSH 发起审批：{ id, toolName, callId, reason }
      if (d.id) {
        acc.approvals.set(d.id, {
          toolName: d.toolName || '',
          reason: clip(d.reason || '', 100),
          at: t,
        });
      }
      break;
    case 'approval/decided':
      // 用户已决定（allowed-once / denied / 取消）：撤掉提醒
      if (d.id) acc.approvals.delete(d.id);
      break;
    case 'step/start':
      acc.turn = d.turn || acc.turn;
      acc.step = d.step || acc.step;
      acc.stepStartedAt = t;
      acc.counts.steps += 1;
      break;
    case 'tool/call': {
      const detail = summarizeArgs(d.name, d.arguments);
      acc.counts.tools += 1;
      if (d.callId) acc.pending.set(d.callId, { name: d.name, detail, at: t });
      pushRecent(acc, {
        callId: d.callId || '',
        label: TOOL_LABELS[d.name] || d.name,
        tool: d.name,
        detail,
        state: 'running',
        at: t,
      });
      break;
    }
    case 'tool/result': {
      const msg = d.message || {};
      const callId = msg.toolCallId || (msg.source && msg.source.callId) || d.toolCallId || '';
      if (callId) acc.pending.delete(callId);
      const entry = acc.recent.find((r) => r.callId === callId);
      if (entry) entry.state = (msg.isError || d.error) ? 'error' : 'succeeded';
      break;
    }
    case 'assistant/message':
      acc.assistantAt = t;
      // dsh-cost-meter 会从 replayState.response.responseModel 识别网关实际返回的型号
      // （如配置 opencode-go/deepseek-v4.1-flash，响应为 deepseek-v4.1-flash）。这是核价键，
      // 不能丢；只透传这个标量，不把响应正文/思考块带进本进程。
      const source = d.message && d.message.source;
      if (source) {
        acc.provider = source.provider || acc.provider;
        acc.model = source.model || acc.model;
      }
      // 本轮花费的原始样本（与 dsh-cost-meter 读取的字段一致）
      if (d.usage) {
        const rawResponse = source && source.replayState && source.replayState.response;
        const responseModel = rawResponse && typeof rawResponse.responseModel === 'string'
          ? rawResponse.responseModel.trim().slice(0, 256) : '';
        acc.turnRows.push({
          type: 'assistant/message',
          seq: ev.seq,
          time: t,
          data: {
            turn: d.turn || acc.turn,
            step: d.step || acc.step,
            provider: acc.provider,
            model: acc.model,
            usage: d.usage,
            message: { source: {
              provider: (source && source.provider) || acc.provider,
              model: (source && source.model) || acc.model,
              ...(responseModel ? { replayState: { response: { responseModel } } } : {}),
            } },
          },
        });
        acc.turnCostCache = null;
      }
      break;
    case 'request/header':
      if (d.header && d.header.config) {
        acc.provider = d.header.config.provider || acc.provider;
        acc.model = d.header.config.model || acc.model;
        acc.headerRow = {
          type: 'request/header',
          seq: ev.seq,
          time: t,
          data: { header: { config: { model: acc.model, provider: acc.provider } } },
        };
      }
      break;
    case 'compaction/summary':
      if (d.usage) {
        acc.turnRows.push({
          type: 'compaction/summary',
          seq: ev.seq,
          time: t,
          data: { turn: d.turn || acc.turn, usage: d.usage, provider: acc.provider, model: acc.model },
        });
        acc.turnCostCache = null;
      }
      break;
    case 'model/selection':
      acc.provider = d.provider || acc.provider;
      acc.model = d.model || acc.model;
      break;
    default:
      break;
  }
}

// ---------------------------------------------------------------------------
// 会话文件发现与增量读取
// ---------------------------------------------------------------------------
const fileCache = new Map(); // absPath -> { offset, acc }

function listSessionFiles() {
  const out = [];
  let workspaces = [];
  try { workspaces = fs.readdirSync(sessionsRoot, { withFileTypes: true }); } catch { return out; }
  for (const ws of workspaces) {
    if (!ws.isDirectory()) continue;
    const wsDir = path.join(sessionsRoot, ws.name);
    let sessions = [];
    try { sessions = fs.readdirSync(wsDir, { withFileTypes: true }); } catch { continue; }
    for (const s of sessions) {
      if (!s.isDirectory() || !s.name.startsWith('session-')) continue;
      const dir = path.join(wsDir, s.name);
      let files = [];
      try { files = fs.readdirSync(dir); } catch { continue; }
      for (const f of files) {
        if (!f.endsWith('.jsonl.zstd')) continue;
        const abs = path.join(dir, f);
        try {
          const st = fs.statSync(abs);
          if (st.size > 0) out.push({ abs, size: st.size, mtime: st.mtimeMs, sessionId: s.name });
        } catch { /* ignore */ }
      }
    }
  }
  return out;
}

function ingest(file) {
  let cache = fileCache.get(file.abs);
  // 文件没变就不重读（每 2 秒扫描时最省的路径）
  if (cache && cache.size === file.size && cache.mtime === file.mtime) return cache.acc;

  let bytes;
  try { bytes = fs.readFileSync(file.abs); } catch { return cache ? cache.acc : null; }

  if (!cache || bytes.length < cache.offset) {
    // 新文件或被重写：整段重建
    cache = { offset: 0, acc: newAcc() };
    fileCache.set(file.abs, cache);
  }
  const frames = splitFrames(bytes);
  let parsed = cache.offset;
  for (const fr of frames) {
    if (fr.end <= cache.offset) continue;
    let text;
    try { text = zlib.zstdDecompressSync(bytes.subarray(fr.start, fr.end)).toString('utf8'); }
    catch { continue; }
    for (const line of text.split('\n')) {
      if (!line.trim()) continue;
      let ev;
      try { ev = JSON.parse(line); } catch { continue; }
      applyEvent(cache.acc, ev);
      parsed = fr.end;
    }
  }
  // 没消费完的尾帧留给下一轮
  const completeEnd = frames.length ? frames[frames.length - 1].end : 0;
  cache.offset = Math.max(cache.offset, parsed, completeEnd ? completeEnd : cache.offset);
  cache.size = bytes.length;
  cache.mtime = file.mtime;
  if (!cache.acc.sessionId) cache.acc.sessionId = file.sessionId;
  if (!cache.acc.workspace) cache.acc.workspace = file.abs;
  return cache.acc;
}

// ---------------------------------------------------------------------------
// 花费账本 / 工作区标题
//
// 重要：DSH 的花费账本（dsh-cost-meter 插件写入）内部金额恒为 **USD**，
// 只在展示层按 config.exchangeRate 折算成用户币种（本机 currency=CNY, rate=7.2）。
// 所以这里同时给出 USD 原始值和折算后的展示值，插件按 money.symbol 显示。
// ---------------------------------------------------------------------------
let ledgerCache = {
  mtime: -1,
  costBySession: new Map(),
  dayTotalUsd: 0,
  money: { currency: 'USD', symbol: '$', exchange_rate: 1 },
};
function todayKey() {
  const d = new Date();
  const p = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`;
}
function readLedger() {
  let st;
  try { st = fs.statSync(ledgerPath); } catch { return ledgerCache; }
  if (st.mtimeMs === ledgerCache.mtime) return ledgerCache;
  try {
    const led = JSON.parse(fs.readFileSync(ledgerPath, 'utf8'));
    const cfg = led.config || {};
    const currency = String(cfg.currency || 'USD').toUpperCase();
    const rate = Number(cfg.exchangeRate) > 0
      ? Number(cfg.exchangeRate)
      : (currency === 'CNY' ? 7.2 : 1);
    const symbol = typeof cfg.symbol === 'string' && cfg.symbol
      ? cfg.symbol
      : (currency === 'CNY' ? '¥' : '$');
    const day = (led.days || {})[todayKey()] || {};
    const map = new Map();
    for (const s of day.sessions || []) if (s && s.id) map.set(s.id, Number(s.cost) || 0);
    ledgerCache = {
      mtime: st.mtimeMs,
      costBySession: map,
      dayTotalUsd: Number(day.cost) || 0,
      money: { currency, symbol, exchange_rate: rate },
      config: led.config || null,
    };
  } catch { /* 账本损坏时沿用旧值 */ }
  return ledgerCache;
}

// 账本 USD → 展示币种（非 CNY 按 1:1，与 DSH 展示层一致）
function toDisplayMoney(usd, money) {
  return money.currency === 'CNY' ? usd * money.exchange_rate : usd;
}

// 本轮花费（USD）：复用 dsh-cost-meter 的回放与计价，输入是本轮 usage 样本。
// 空闲时保留最后结束那一轮的结果，界面上显示为「上轮花费」。
// totalUsd 是总等值（API + Plan），planUsd 是其中按模型价折算的订阅用量（cost - apiCost）。
// 老版 dsh-cost-meter 没有 apiCost / calls 时 planUsd=null，保持旧行为、不猜金额。
function turnCost(acc) {
  if (!costMods || !ledgerCache.config || !acc.turnRows.length) return null;
  const key = acc.turnRows.length + ':' + (acc.lastEventAt || 0) + ':' + ledgerCache.mtime;
  if (acc.turnCostCache && acc.turnCostCache.key === key) return acc.turnCostCache.value;
  let value = null;
  try {
    const rows = [acc.sessionRow, acc.headerRow, ...acc.turnRows].filter(Boolean);
    const replayed = costMods.replay(rows, ledgerCache.config, null, true);
    const result = costMods.cost(replayed.samples || [], ledgerCache.config);
    if (Number.isFinite(result.cost)) {
      const hasSplit = Number.isFinite(result.apiCost) && Array.isArray(result.calls);
      const planCalls = hasSplit ? result.calls.filter((call) => call && call.plan === true) : [];
      value = {
        totalUsd: result.cost,
        planUsd: hasSplit ? Math.max(0, result.cost - result.apiCost) : null,
        // 只有全部 Plan 调用都已核价才可展示；未核价的旧型号不能冒充 ¥0.00。
        planPriced: planCalls.length > 0 && planCalls.every((call) => call.priced === true),
      };
    }
  } catch {
    value = null;   // 计价失败不影响其它字段
  }
  acc.turnCostCache = { key, value };
  return value;
}

let workspaceCache = { mtime: -1, byPath: new Map() };
function readWorkspaces() {
  let st;
  try { st = fs.statSync(workspacePath); } catch { return workspaceCache.byPath; }
  if (st.mtimeMs === workspaceCache.mtime) return workspaceCache.byPath;
  try {
    const raw = JSON.parse(fs.readFileSync(workspacePath, 'utf8'));
    const map = new Map();
    const table = (raw.tables && raw.tables.workspaces) || {};
    for (const id of Object.keys(table)) {
      const w = table[id];
      if (w && w.path) map.set(String(w.path).toLowerCase(), clip(w.title || path.basename(w.path), 20));
    }
    workspaceCache = { mtime: st.mtimeMs, byPath: map };
  } catch { /* ignore */ }
  return workspaceCache.byPath;
}

// ---------------------------------------------------------------------------
// 汇总
// ---------------------------------------------------------------------------
function stateOf(acc, now) {
  if (acc.turnEndedAt && acc.turnEndedAt >= acc.turnStartedAt) return 'idle';
  if (!acc.turnStartedAt) return 'idle';
  // 有工具调用还没回结果（可能在跑长命令/等审批），无条件算运行中
  if (acc.pending.size > 0 || acc.approvals.size > 0) return 'running';
  if (now - acc.lastEventAt <= RUNNING_TTL_MS) return 'running';
  return 'paused';
}

// 待用户确认：审批（approval/asked 未 decided）优先，其次是 ask_user_question 的挂起调用。
// 只用于提醒；桥接不、也不能替用户在 DSH 里做决定。
function pendingOf(acc) {
  if (!acc) return null;
  const approvals = [...acc.approvals.entries()];
  if (approvals.length) {
    const [id, a] = approvals[0];
    return {
      kind: 'approval',
      id,
      since: (a && a.at) || 0,
      tool: (a && a.toolName) || '',
      detail: (a && a.reason) || '',
      count: approvals.length,
    };
  }
  for (const [callId, p] of acc.pending) {
    if (p && p.name === 'ask_user_question') {
      return {
        kind: 'question',
        id: callId,
        since: p.at || 0,
        tool: 'ask_user_question',
        detail: p.detail || '',
        count: 1,
      };
    }
  }
  return null;
}

function actionOf(acc, state) {
  const now = Date.now();
  const pendingList = [...acc.pending.values()];
  if (pendingList.length) {
    const p = pendingList[pendingList.length - 1];
    return { label: TOOL_LABELS[p.name] || p.name || '执行工具', detail: p.detail || '', started_at: p.at };
  }
  if (state === 'running') {
    return { label: '等待模型输出', detail: acc.step ? `第 ${acc.step} 步` : '', started_at: acc.stepStartedAt || now };
  }
  if (state === 'paused') return { label: '会话中断', detail: 'DSH 可能已退出', started_at: acc.lastEventAt };
  return { label: '空闲', detail: '', started_at: acc.lastEventAt };
}

function buildSnapshot() {
  const now = Date.now();
  const files = listSessionFiles();
  const workspaces = readWorkspaces();
  const ledger = readLedger();
  const money = ledger.money;
  const agents = [];

  for (const file of files) {
    if (now - file.mtime > SESSION_TTL_MS) continue;
    const acc = ingest(file);
    if (!acc || !acc.lastEventAt) continue;
    if (now - acc.lastEventAt > SESSION_TTL_MS) continue;
    // 只有会话头/投递确认、没真正跑过回合的目录（常见于空会话）不展示
    if (acc.counts.turns === 0 && acc.counts.steps === 0) continue;
    const state = stateOf(acc, now);
    const wsPath = acc.workspace || '';
    const turnCostInfo = turnCost(acc);
    const turnUsd = turnCostInfo ? turnCostInfo.totalUsd : null;
    const planUsd = turnCostInfo ? turnCostInfo.planUsd : null;
    agents.push({
      provider: 'dsh',
      session_id: acc.sessionId || file.sessionId,
      workspace: wsPath,
      workspace_name: workspaces.get(wsPath.toLowerCase())
        || (wsPath ? path.basename(wsPath) : '未知工作区'),
      title: acc.title || '未命名会话',
      state,
      model: acc.model,
      // 模型来源（DSH provider id，如 deepseek-official / deepseek-account / opencode-go）。
      // 插件据此区分官网 DeepSeek 与外部通道；未知 provider 一律当外部处理。
      model_provider: acc.provider || '',
      turn: acc.turn,
      step: acc.step,
      turn_started_at: acc.turnStartedAt,
      step_started_at: acc.stepStartedAt,
      last_event_at: acc.lastEventAt,
      counts: acc.counts,
      // 花费：turn_cost 是本轮（空闲时是上一轮）；day_total 是今天全部会话，仅作参考
      turn_cost: turnUsd == null ? null : Number(toDisplayMoney(turnUsd, money).toFixed(4)),
      turn_cost_usd: turnUsd == null ? null : Number(turnUsd.toFixed(4)),
      // Plan 等值：本轮内订阅调用的 API 等值部分，与 apiCost（真金白银）分开；老版本插件时为 null
      turn_plan_cost: planUsd == null ? null : Number(toDisplayMoney(planUsd, money).toFixed(4)),
      turn_plan_cost_usd: planUsd == null ? null : Number(planUsd.toFixed(4)),
      turn_plan_priced: !!(turnCostInfo && turnCostInfo.planPriced),
      cost_day_total: Number(toDisplayMoney(ledger.dayTotalUsd, money).toFixed(4)),
      cost_day_total_usd: Number(ledger.dayTotalUsd.toFixed(4)),
      pending: pendingOf(acc),
      current: actionOf(acc, state),
      recent: acc.recent.slice(0, MAX_RECENT).map((r) => ({
        label: r.label, detail: r.detail, state: r.state, at: r.at,
      })),
    });
  }

  agents.sort((a, b) => b.last_event_at - a.last_event_at);
  return {
    schema: 1,
    generated_at: now,
    host: HOSTNAME,
    money: { currency: money.currency, symbol: money.symbol, exchange_rate: money.exchange_rate },
    agents: agents.slice(0, MAX_AGENTS),
  };
}

let snapshot = { schema: 1, generated_at: Date.now(), agents: [] };

function refreshSnapshot() {
  try {
    snapshot = buildSnapshot();
    if (DEBUG) {
      const head = snapshot.agents[0];
      console.log(new Date().toLocaleTimeString(), 'agents=' + snapshot.agents.length,
        head ? `focus_state=${head.state} step=${head.step} tools=${head.counts ? head.counts.tools : 0}` : '(none)');
    }
  } catch (err) {
    console.error('snapshot failed:', err && err.message);
  }
}

// ---------------------------------------------------------------------------
// HTTP 服务
// ---------------------------------------------------------------------------
const server = http.createServer((req, res) => {
  const url = req.url || '/';
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    res.writeHead(405, { 'content-type': 'text/plain; charset=utf-8' });
    return res.end('GET only');
  }
  if (url.split('?')[0] === '/status') {
    if (DEBUG) console.log(new Date().toLocaleTimeString(), '/status <-', req.headers['user-agent'] || '?');
    const body = JSON.stringify(snapshot);
    res.writeHead(200, {
      'content-type': 'application/json; charset=utf-8',
      'cache-control': 'no-store',
      'content-length': Buffer.byteLength(body),
    });
    return res.end(req.method === 'HEAD' ? undefined : body);
  }
  res.writeHead(200, { 'content-type': 'text/plain; charset=utf-8' });
  res.end('Windows Island · DSH 工作进度桥接\n只读接口：http://' + HOST + ':' + PORT + '/status\n');
});

server.on('error', (err) => {
  if (err && err.code === 'EADDRINUSE') {
    console.error(`端口 ${PORT} 已被占用。可能桥接已经在运行；或设置 ISLAND_BRIDGE_PORT 换一个端口。`);
  } else {
    console.error('桥接启动失败:', err && err.message);
  }
  process.exitCode = 1;
});

// 先装载计价函数再开始刷新，避免第一个快照缺本轮花费
await loadCostMeter();
refreshSnapshot();

server.listen(PORT, HOST, () => {
  console.log(`Windows Island · DSH 工作进度桥接已启动：http://${HOST}:${PORT}/status`);
  console.log(`DSH 目录：${DSH_HOME}`);
  console.log('在 Windows Island 设置里可用 ISLAND_BRIDGE_URL 指向该地址；按 Ctrl+C 停止。');
  refreshSnapshot();
  setInterval(refreshSnapshot, POLL_MS);
});
