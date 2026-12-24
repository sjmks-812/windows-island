// launch.mjs — 后台启动编译产物（GUI 进程不能挂在调用方进程树上，否则工具调用会一直等它退出）
// 用法:
//   node .tools/launch.mjs out/Island.dll          → dotnet exec Island.dll
//   node .tools/launch.mjs out/Island.exe          → 直接跑 apphost
// pid 写入 <artifact>.pid
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const target = path.resolve(process.argv[2] ?? 'bin/Release/net10.0-windows/Island.exe');
const pidFile = process.argv[3] ? path.resolve(process.argv[3]) : target.replace(/\.(dll|exe)$/i, '.pid');
if (!fs.existsSync(target)) { console.error('missing: ' + target); process.exit(1); }

const isExe = target.toLowerCase().endsWith('.exe');
const child = isExe
  ? spawn(target, [], { detached: true, stdio: 'ignore', cwd: path.dirname(target) })
  : spawn('dotnet', ['exec', target], { detached: true, stdio: 'ignore', cwd: path.dirname(target) });

child.unref();
fs.mkdirSync(path.dirname(pidFile), { recursive: true });
fs.writeFileSync(pidFile, String(child.pid), 'utf8');
console.log(child.pid);
