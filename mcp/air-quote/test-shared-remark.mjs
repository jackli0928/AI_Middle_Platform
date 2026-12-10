import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const child = spawn('node', [server], {
  stdio: ['pipe', 'pipe', 'inherit'], env: { ...process.env, AIR_QUOTE_PL_KEY: 'dummy' },
});
let buffer = '';
const pending = new Map();
child.stdout.on('data', chunk => {
  buffer += chunk.toString();
  let index;
  while ((index = buffer.indexOf('\n')) >= 0) {
    const line = buffer.slice(0, index); buffer = buffer.slice(index + 1);
    if (!line.trim()) continue;
    const msg = JSON.parse(line);
    if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id); }
  }
});
let seq = 0;
function call(method, params) {
  const id = String(++seq);
  return new Promise(resolve => {
    pending.set(id, resolve);
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
}
await call('initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'test', version: '1.0' } });

const base = { origin: 'EHU', destination: 'PRG', piece: 49, gross_weight: 400, volume: 4.13,
  packing: '托盘', all_content: 'PRG,49 PLT/400 KGS/4.13 CBM，货好时间15号',
  snapshot_expiry_date: '2026-12-13' };
const full = '货交广深卡车费(平重货1/KG，泡货180/方)(MIN200) +送货费150，特殊货物单询/备装-2/KG 快件+2/KG(不含报关费)';
const half = '货交广深卡车费(平重货1/KG,泡货180/方)(MIN200) +送货费150,特殊货物单询/备装-2/KG \n快件+2/KG(不含报关费)';
const different = '广深交货+1，55分泡';

async function replyOf(feesRemarks, prices = ['39.00', '40.00', '42.00']) {
  const quotes = feesRemarks.map((fees_remarks, index) => ({ company_code: 'O3',
    line: 'EHU-FRA-PRG', price: prices[index], price_unit: 'CNY/KG', weight_grade: '+500', fees_remarks }));
  const result = await call('tools/call', { name: 'filter_air_quote_result',
    arguments: { ...base, snapshot_quotes: quotes } });
  return JSON.parse(result.result.content[0].text).customerReply;
}

// Same remark with full/half width punctuation + line break -> one heading remark, none on rows.
const merged = await replyOf([full, half, half]);
assert.match(merged, /\*\*方案 1｜O3　EHU-FRA-PRG[^\n]*备注：货交广深卡车费/);
assert.equal((merged.match(/备注：/g) ?? []).length, 1);
assert.doesNotMatch(merged, /39\.00CNY\/KG[^\n]*备注：/);
assert.doesNotMatch(merged, /40\.00CNY\/KG[^\n]*备注：/);
assert.doesNotMatch(merged, /42\.00CNY\/KG[^\n]*备注：/);
assert.match(merged, /\+送货费150\*\*/);

// Genuinely different remarks stay on their own rows (no information loss).
const separate = await replyOf([full, different, different]);
assert.equal((separate.match(/备注：/g) ?? []).length, 3);
assert.match(separate, /39\.00CNY\/KG[^\n]*备注：货交广深卡车费/);
assert.match(separate, /40\.00CNY\/KG[^\n]*备注：55分泡；广深交货\+1/);

// Identical remarks collapse as before.
const identical = await replyOf([different, different, different]);
assert.match(identical, /\*\*方案 1｜O3　EHU-FRA-PRG[^\n]*备注：55分泡；广深交货\+1\*\*/);
assert.equal((identical.match(/备注：/g) ?? []).length, 1);

console.log('Shared plan remark: normalized merge, distinct preservation and identical collapse passed.');
child.kill();
