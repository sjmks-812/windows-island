#!/usr/bin/env node
// build-tools.mjs — 编译 .tools/verify.mjs 用到的两个小工具（Shot.dll / Mouse.dll）
//
// 用法: node .tools/build-tools.mjs
// 产物: .tools/bin/Shot.dll、.tools/bin/Mouse.dll 及各自的 runtimeconfig.json（已 gitignore）
//
// 只用本机已安装的 .NET SDK 自带的 Roslyn（csc.dll）与引用程序集，不引 NuGet 包、不联网。
// SDK 位置：DOTNET_ROOT 环境变量，或常见安装目录（Program Files\dotnet 等）/ PATH 里的 dotnet.exe。
// 仅在 Windows 上有意义（Shot 依赖 System.Drawing 截屏，Mouse 用 SendInput 发鼠标事件）。

import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const SRC_DIR = path.join(ROOT, '.tools', 'src');
const BIN_DIR = path.join(ROOT, '.tools', 'bin');
const OBJ_DIR = path.join(ROOT, '.tools', 'obj');

function fail(msg) {
  console.error('[build-tools] ' + msg);
  process.exit(1);
}

function cmpVersion(a, b) {
  const pa = a.split(/[.\-+]/).map((x) => (/^\d+$/.test(x) ? +x : x));
  const pb = b.split(/[.\-+]/).map((x) => (/^\d+$/.test(x) ? +x : x));
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const x = pa[i] ?? -1;
    const y = pb[i] ?? -1;
    if (x === y) continue;
    if (typeof x === 'number' && typeof y === 'number') return x - y;
    return String(x) < String(y) ? -1 : 1;
  }
  return 0;
}

function subdirs(p) {
  try {
    return fs
      .readdirSync(p, { withFileTypes: true })
      .filter((d) => d.isDirectory())
      .map((d) => d.name)
      .sort(cmpVersion);
  } catch {
    return [];
  }
}

function latestDir(p) {
  const dirs = subdirs(p);
  if (!dirs.length) fail('目录为空或不存在: ' + p);
  return path.join(p, dirs[dirs.length - 1]);
}

/** 定位 .NET 根目录（不启动子进程，避免受限环境里捕获管道失败）。 */
function findDotnetRoot() {
  const candidates = [];
  if (process.env.DOTNET_ROOT) candidates.push(process.env.DOTNET_ROOT);
  if (process.env.ProgramFiles) candidates.push(path.join(process.env.ProgramFiles, 'dotnet'));
  if (process.env['ProgramFiles(x86)']) candidates.push(path.join(process.env['ProgramFiles(x86)'], 'dotnet'));
  candidates.push('C:\\Program Files\\dotnet');
  for (const dir of (process.env.PATH || '').split(path.delimiter)) {
    if (dir && fs.existsSync(path.join(dir, 'dotnet.exe'))) candidates.push(dir);
  }
  const seen = new Set();
  for (const c of candidates) {
    const norm = path.resolve(c);
    if (seen.has(norm)) continue;
    seen.add(norm);
    if (fs.existsSync(path.join(norm, 'sdk')) && fs.existsSync(path.join(norm, 'packs'))) return norm;
  }
  return null;
}

const dotnetRoot = findDotnetRoot();
if (!dotnetRoot) fail('找不到 .NET SDK：请安装 .NET 10 SDK，或把 DOTNET_ROOT 设为 dotnet 根目录');
const sdkDir = latestDir(path.join(dotnetRoot, 'sdk'));
const sdkVersion = path.basename(sdkDir);
const csc = path.join(sdkDir, 'Roslyn', 'bincore', 'csc.dll');
if (!fs.existsSync(csc)) fail('找不到 Roslyn 编译器: ' + csc);

function refFiles(packId) {
  const packRoot = path.join(dotnetRoot, 'packs', packId);
  if (!fs.existsSync(packRoot)) fail('找不到引用程序集包: ' + packRoot + '（请安装 .NET 10 SDK / Windows Desktop 组件）');
  const pack = latestDir(packRoot);
  const refDir = latestDir(path.join(pack, 'ref'));
  const files = fs
    .readdirSync(refDir)
    .filter((f) => f.toLowerCase().endsWith('.dll'))
    .map((f) => path.join(refDir, f));
  return files;
}

function compile({ name, source, main, desktop }) {
  fs.mkdirSync(BIN_DIR, { recursive: true });
  fs.mkdirSync(OBJ_DIR, { recursive: true });
  const outDll = path.join(BIN_DIR, name + '.dll');
  const refs = [];
  const core = refFiles('Microsoft.NETCore.App.Ref');
  if (desktop) {
    const desk = refFiles('Microsoft.WindowsDesktop.App.Ref');
    const deskNames = new Set(desk.map((f) => path.basename(f).toLowerCase()));
    for (const f of core) if (!deskNames.has(path.basename(f).toLowerCase())) refs.push(f);
    refs.push(...desk);
  } else {
    refs.push(...core);
  }
  const rsp = [
    '-nologo',
    '-nostdlib+',
    '-target:exe',
    '-platform:anycpu',
    '-langversion:latest',
    '-unsafe+',
    '-optimize+',
    '-deterministic+',
    '-debug-',
    '-out:"' + outDll + '"',
    '-main:' + main,
    ...refs.map((r) => '-r:"' + r + '"'),
    '"' + path.join(SRC_DIR, source) + '"',
  ];
  const rspPath = path.join(OBJ_DIR, name + '.rsp');
  // csc 读 rsp 需要 UTF-8 BOM（否则中文路径会按 ANSI 解码）
  fs.writeFileSync(rspPath, '\uFEFF' + rsp.join('\n'), 'utf8');
  console.log(`[build-tools] ${name} <- ${source} (SDK ${sdkVersion}, ${path.basename(dotnetRoot)})`);
  const res = spawnSync('dotnet', ['exec', csc, '@' + rspPath], { stdio: 'inherit', cwd: ROOT });
  if (res.error) fail(res.error.message);
  if (res.status !== 0) fail(`${name} 编译失败 (exit=${res.status})`);

  const fw = desktop ? 'Microsoft.WindowsDesktop.App' : 'Microsoft.NETCore.App';
  const rtVer = path.basename(latestDir(path.join(dotnetRoot, 'shared', fw)));
  fs.writeFileSync(
    path.join(BIN_DIR, name + '.runtimeconfig.json'),
    JSON.stringify(
      {
        runtimeOptions: {
          tfm: 'net10.0',
          framework: { name: fw, version: rtVer },
          configProperties: { 'System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization': false },
        },
      },
      null,
      2
    ) + '\n',
    'utf8'
  );
  console.log(`[build-tools] ok -> ${path.relative(ROOT, outDll)} (${fw} ${rtVer})`);
}

compile({ name: 'Shot', source: 'Shot.cs', main: 'Island.ShotTool', desktop: true });
compile({ name: 'Mouse', source: 'Mouse.cs', main: 'Island.MouseTool', desktop: false });
console.log('[build-tools] 完成：node .tools/verify.mjs 可直接运行（需要交互式 Windows 桌面）。');
