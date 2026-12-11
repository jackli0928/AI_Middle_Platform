import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { customerCargoRequirement, interpretRemarks,
  visibleRemarkDisplay, cargoRemarkMismatch } from './remarks.mjs';

const inquiry = { all_content: 'MLE 369CTNS/4491.2KG/24.858CBM', volume: 24.858, packing: '纸箱' };
const target = 'TK-PLUS 限散货，价格仓位单票确认，不分泡';

// Target remark: verbatim, original order, no cargo restriction created.
const parsed = interpretRemarks(target);
assert.deepEqual(parsed.display, ['限散货', '不分泡']);
assert.deepEqual(parsed.restrictions, []);
assert.deepEqual(visibleRemarkDisplay(parsed, inquiry), ['限散货', '不分泡']);
assert.equal(cargoRemarkMismatch(parsed, customerCargoRequirement('普通货物'), inquiry), false);

// Other packaging forms and negative volume-share wordings.
assert.deepEqual(interpretRemarks('只接托盘；不可分泡').display, ['只接托盘', '不可分泡']);
assert.deepEqual(interpretRemarks('限散箱，价格仓位单询确认').display, ['限散箱']);
assert.deepEqual(interpretRemarks('不拆泡').display, ['不拆泡']);
assert.deepEqual(interpretRemarks('不参与分泡').display, ['不参与分泡']);

// Negative cases: surcharges must not be mistaken for packaging limits;
// "不限…" must not be displayed as a restriction.
assert.deepEqual(interpretRemarks('托盘+1').display, []);
assert.deepEqual(interpretRemarks('55分泡 托盘+1').display, ['55分泡']);
assert.deepEqual(interpretRemarks('不限散货').display, []);
assert.deepEqual(interpretRemarks('不限托盘；55分泡').display, ['55分泡']);

// Existing rules unchanged.
assert.deepEqual(interpretRemarks('55分泡；可接第二部分锂电').display, ['55分泡', '可接第二部分锂电']);
assert.deepEqual(interpretRemarks('可收带电普货/不收温控').display, ['可收带电普货', '不收温控货']);
assert.deepEqual(interpretRemarks('cargo_type: 带电；55分泡；价格已含附加费').display, ['55分泡']);

// End-to-end replay of the 2026-12-10 18:17 MLE inquiry.
const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const child = spawn(process.execPath, [server], { stdio: ['pipe', 'pipe', 'inherit'],
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'dummy' } });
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
await call('initialize', { protocolVersion: '2025-03-26', capabilities: {},
  clientInfo: { name: 'test', version: '1.0' } });
const quotes = [
  { company_code: 'TK', line: 'SZX-IST-MLE', price: '102.50', price_unit: 'CNY/KG',
    weight_grade: '+1000', cw_type: '散货', bw_infos: '12  截单：前一天20:00',
    fees_remarks: target, effect_time: '2025-12-06' },
  { company_code: 'HU', line: 'PKX-MLE', price: '15.50', price_unit: 'CNY/KG',
    weight_grade: '+1000', fees_remarks: '直飞' },
  { company_code: 'MU', line: 'CAN-PVG-MLE', price: '18.50', price_unit: 'CNY/KG',
    weight_grade: '+1000', fees_remarks: '托盘+2 仓位单询确认 带锂电单询，客机' },
];
const result = await call('tools/call', { name: 'filter_air_quote_result', arguments: {
  destination: 'MLE', piece: 369, gross_weight: 4491.2, volume: 24.858, packing: '纸箱',
  all_content: 'MLE 369CTNS/4491.2KG/24.858CBM',
  snapshot_quotes: quotes, snapshot_expiry_date: '2026-12-13',
} });
const reply = JSON.parse(result.result.content[0].text).customerReply;
assert.match(reply, /\*\*方案 1｜TK　SZX-IST-MLE[^\n]*备注：限散货；不分泡\*\*/);
assert.match(reply, /102\.50CNY\/KG\s+散货\*\*/);
assert.match(reply, /空运报价｜SZX → MLE/);
console.log('Packaging/negative-share remark display: unit tests + MLE replay passed.');
child.kill();
