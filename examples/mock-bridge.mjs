#!/usr/bin/env node
// mock-bridge.mjs — 演示 / 调试用的本机假桥接（零依赖，Node 18+）
//
// 作用：在 127.0.0.1 上实现 Windows Island 使用的 GET /status 协议，
// 返回 tests/fixtures/*.json 里的合成演示数据（时间戳会平移到"当前时刻"，
// 这样等待时长、最近动作时间看起来是实时的）。
//
// 用法：
//   node examples/mock-bridge.mjs
//   node examples/mock-bridge.mjs --scenario pending --port 8787 --delay 0
//   node examples/mock-bridge.mjs --scenario question --port 0
//
// 选项：
//   --scenario <idle|multi|pending|question>   演示场景，默认 multi
//   --port <0-65535>                            监听端口，默认 8787（也可用环境变量 PORT；0 = 系统分配）
//   --delay <毫秒>                              每次响应前的人为延迟，默认 0
//   --help                                      显示帮助
//
// 端点：
//   GET  /status   → 当前场景的 StatusSnapshot（schema 1）
//   GET/POST /poke → {"ok":true,"at":...}（预留：某些桥接实现用它触发刷新；本应用不使用）
//   GET  /         → 纯文本说明
//
// 仅监听 127.0.0.1，不访问外网、不读写用户数据；Ctrl+C 退出。
// 这是演示服务器，不是生产桥接：真实任务进度请实现 docs/bridge-protocol.md 的协议
// （或把已有 bridge.mjs 放到 %LOCALAPPDATA%\WindowsIsland\bridge\ 下，供托盘「启动桥接」拉起）。
//
// 也可以作为模块导入（tests/checks.mjs 用它在进程内起服务）：
//   import { createMockServer, loadSnapshot } from '../examples/mock-bridge.mjs';

import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const FIXTURE_DIR = path.join(ROOT, 'tests', 'fixtures');
export const SCENARIOS = ['idle', 'multi', 'pending', 'question'];
const TIME_KEYS = new Set([
  'generated_at',
  'turn_started_at',
  'step_started_at',
  'last_event_at',
  'since',
  'started_at',
  'at',
]);

export const USAGE = `mock-bridge — Windows Island 的演示桥接（仅本机 127.0.0.1）

用法:
  node examples/mock-bridge.mjs [--scenario <idle|multi|pending|question>] [--port <port>] [--delay <ms>]

选项:
  --scenario   演示场景，默认 multi
  --port       监听端口，默认 8787（也读环境变量 PORT；0 = 系统分配）
  --delay      每次响应前的人为延迟（毫秒），默认 0
  --help       显示本帮助

场景（数据在 tests/fixtures/ 下，全部为合成演示数据）:
  multi        3 个运行中的示例任务（含 Plan 等值 / 外部模型 / 官方按量三种花费显示）
  idle         没有运行中的任务 → 收起态显示性能胶囊
  pending      1 个等待审批的任务（琥珀色）
  question     1 个等待回答的任务（蓝色）

服务启动后，直接在另一个终端启动 Island（无需设置 ISLAND_MOCK）:
  dotnet build Island.csproj -c Release
  .\\bin\\Release\\net10.0-windows\\Island.exe
`;

function fail(msg) {
  console.error('[mock-bridge] ' + msg);
  process.exit(1);
}

export function parseArgs(argv, env = process.env) {
  const opts = {
    scenario: SCENARIOS.includes(env.SCENARIO) ? env.SCENARIO : 'multi',
    port: env.PORT != null && env.PORT !== '' ? Number(env.PORT) : 8787,
    delay: 0,
    help: false,
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--help' || arg === '-h') {
      opts.help = true;
    } else if (arg === '--scenario') {
      const v = argv[++i];
      if (!SCENARIOS.includes(v)) throw new Error(`未知场景: ${v}（可选: ${SCENARIOS.join(', ')}）`);
      opts.scenario = v;
    } else if (arg === '--port') {
      opts.port = Number(argv[++i]);
    } else if (arg === '--delay') {
      opts.delay = Number(argv[++i]);
    } else {
      throw new Error(`未知参数: ${arg}（--help 查看用法）`);
    }
  }
  if (!Number.isInteger(opts.port) || opts.port < 0 || opts.port > 65535) {
    throw new Error('--port 必须是 0–65535 的整数（0 = 由系统分配空闲端口）');
  }
  if (!Number.isFinite(opts.delay) || opts.delay < 0) throw new Error('--delay 必须是非负毫秒数');
  return opts;
}

/** 读取场景 fixture，并把所有时间戳平移到当前时刻（保留相对间隔）。 */
export function loadSnapshot(scenario, now = Date.now()) {
  const file = path.join(FIXTURE_DIR, scenario + '.json');
  const raw = JSON.parse(fs.readFileSync(file, 'utf8'));
  const delta = now - (Number(raw.generated_at) || now);
  const shift = (value) => {
    if (Array.isArray(value)) return value.map(shift);
    if (value && typeof value === 'object') {
      const out = {};
      for (const [k, v] of Object.entries(value)) {
        out[k] = TIME_KEYS.has(k) && typeof v === 'number' ? v + delta : shift(v);
      }
      return out;
    }
    return value;
  };
  return shift(raw);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function send(res, status, contentType, body) {
  res.writeHead(status, {
    'Content-Type': contentType,
    'Cache-Control': 'no-store',
    'Content-Length': Buffer.byteLength(body),
  });
  res.end(body);
}

function sendJson(res, status, obj) {
  send(res, status, 'application/json; charset=utf-8', JSON.stringify(obj));
}

async function handle(req, res, opts) {
  const url = new URL(req.url || '/', 'http://127.0.0.1');
  const pathname = url.pathname;
  const method = (req.method || 'GET').toUpperCase();

  if (pathname === '/status') {
    if (method !== 'GET' && method !== 'HEAD') {
      sendJson(res, 405, { error: 'method not allowed' });
      return;
    }
    const snapshot = loadSnapshot(opts.scenario);
    const body = JSON.stringify(snapshot) + '\n';
    if (method === 'HEAD') {
      res.writeHead(200, {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'no-store',
        'Content-Length': Buffer.byteLength(body),
      });
      res.end();
      return;
    }
    await sleep(opts.delay);
    send(res, 200, 'application/json; charset=utf-8', body);
    return;
  }

  if (pathname === '/poke') {
    if (method !== 'POST' && method !== 'GET') {
      sendJson(res, 405, { error: 'method not allowed' });
      return;
    }
    await sleep(opts.delay);
    sendJson(res, 200, { ok: true, at: Date.now() });
    return;
  }

  if (pathname === '/' && (method === 'GET' || method === 'HEAD')) {
    const text = [
      'Windows Island mock bridge',
      `scenario: ${opts.scenario}`,
      '',
      'GET  /status  -> StatusSnapshot JSON（合成演示数据，时间戳实时平移）',
      'GET  /poke    -> {"ok":true}',
      '',
      '说明：演示服务器，无真实任务；协议见 docs/bridge-protocol.md。',
    ].join('\n');
    send(res, 200, 'text/plain; charset=utf-8', text + '\n');
    return;
  }

  sendJson(res, 404, { error: 'not found', paths: ['/status', '/poke'] });
}

/** 创建（未监听的）演示服务器；tests/checks.mjs 在进程内直接使用。 */
export function createMockServer(opts) {
  if (!SCENARIOS.includes(opts.scenario)) throw new Error('未知场景: ' + opts.scenario);
  return http.createServer((req, res) => {
    handle(req, res, opts).catch((err) => {
      console.error('[mock-bridge] request error:', err && err.message ? err.message : err);
      try {
        sendJson(res, 500, { error: 'internal mock error' });
      } catch {
        /* 响应可能已发出 */
      }
    });
  });
}

function main() {
  let opts;
  try {
    opts = parseArgs(process.argv.slice(2));
  } catch (e) {
    fail(e.message + '\n\n' + USAGE);
  }
  if (opts.help) {
    process.stdout.write(USAGE);
    return;
  }
  const server = createMockServer(opts);
  server.on('error', (err) => {
    if (err && err.code === 'EADDRINUSE') {
      console.error(`[mock-bridge] 端口 ${opts.port} 已被占用：换一个 --port，或先停掉占用它的程序（真实桥接可能正在运行）。`);
    } else {
      console.error('[mock-bridge] 启动失败:', err && err.message ? err.message : err);
    }
    process.exit(1);
  });
  server.listen(opts.port, '127.0.0.1', () => {
    const addr = server.address();
    const port = addr && typeof addr === 'object' ? addr.port : opts.port;
    console.log(`[mock-bridge] scenario=${opts.scenario} delay=${opts.delay}ms`);
    console.log(`[mock-bridge] listening on http://127.0.0.1:${port}/status  (Ctrl+C to stop)`);
  });
  const shutdown = () => {
    server.close(() => process.exit(0));
    setTimeout(() => process.exit(0), 500).unref();
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);
}

const invokedPath = process.argv[1] ? path.resolve(process.argv[1]) : '';
const selfPath = path.resolve(fileURLToPath(import.meta.url));
if (invokedPath && invokedPath.toLowerCase() === selfPath.toLowerCase()) main();
