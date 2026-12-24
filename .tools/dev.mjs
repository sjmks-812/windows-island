#!/usr/bin/env node
// dev.mjs — Windows 本地开发辅助（构建 / 后台启动 / 停止）
//
//   node .tools/dev.mjs build   结束正在运行的 Island.exe（避免占用输出文件）→ dotnet build -c Release
//   node .tools/dev.mjs run     build 后后台启动 bin\Release\net10.0-windows\Island.exe（pid 写到 .tools\Island.pid）
//   node .tools/dev.mjs stop    结束 Island.exe
//
// 说明：
// - `run` 只是方便本地调试，不是安装器；程序默认把配置写到 %LOCALAPPDATA%\WindowsIsland\settings.json。
//   调试/截图时请用 ISLAND_SETTINGS_DIR 指向临时目录，避免污染真实配置（见 docs/configuration.md）。
// - 日志写到 exe 同目录的 island.log（bin 产物，已 gitignore）。
// - 只用 Node 内置模块；Node 18+，不需要任何 npm 依赖。

import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const PID_FILE = path.join(ROOT, '.tools', 'Island.pid');
const BUILD_DIR = path.join(ROOT, 'bin', 'Release', 'net10.0-windows');
const EXE = path.join(BUILD_DIR, 'Island.exe');
const cmd = process.argv[2] ?? 'run';

function stop() {
  spawnSync('taskkill', ['/IM', 'Island.exe', '/F'], { stdio: 'ignore', windowsHide: true });
  try {
    fs.unlinkSync(PID_FILE);
  } catch {
    /* 没有 pid 文件也无妨 */
  }
  const deadline = Date.now() + 3000;
  while (Date.now() < deadline) {
    try {
      if (fs.existsSync(EXE)) fs.accessSync(EXE, fs.constants.W_OK);
      return;
    } catch {
      spawnSync('cmd', ['/c', 'ping', '-n', '1', '-w', '120', '127.0.0.1'], { stdio: 'ignore' });
    }
  }
}

function build() {
  console.log('[dev] dotnet build Island.csproj -c Release');
  const res = spawnSync('dotnet', ['build', 'Island.csproj', '-c', 'Release', '--nologo', '-v', 'minimal'], {
    stdio: 'inherit',
    cwd: ROOT,
  });
  if (res.error) {
    console.error('[dev] 无法执行 dotnet：' + res.error.message);
    process.exit(1);
  }
  if (res.status !== 0) process.exit(res.status ?? 1);
}

function launch() {
  if (!fs.existsSync(EXE)) {
    console.error('[dev] 缺少构建产物: ' + EXE);
    process.exit(1);
  }
  const res = spawnSync(process.execPath, [path.join(ROOT, '.tools', 'launch.mjs'), EXE, PID_FILE], {
    stdio: 'inherit',
    cwd: ROOT,
  });
  if (res.status !== 0) process.exit(res.status ?? 1);
  console.log('[dev] 已后台启动；日志: ' + path.join(BUILD_DIR, 'island.log') + '；停止: node .tools/dev.mjs stop');
}

if (cmd === 'stop') {
  stop();
} else if (cmd === 'build') {
  stop();
  build();
} else if (cmd === 'run') {
  stop();
  build();
  launch();
} else {
  console.error('用法: node .tools/dev.mjs build | run | stop');
  process.exit(2);
}
