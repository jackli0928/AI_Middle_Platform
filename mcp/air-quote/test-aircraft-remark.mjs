import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { customerCargoRequirement, interpretRemarks,
  visibleRemarkDisplay, cargoRemarkMismatch } from './remarks.mjs';

const inquiry = { all_content: 'MLE 369CTNS/4491.2KG/24.858CBM', volume: 24.858, packing: '纸箱' };

// Verbatim aircraft phrases — full segment including schedule codes / frequency / city code.
for (const phrase of [
  'daily宽体', 'Daily宽体', 'TAS 二程货机', 'DFW 二程宽体', 'AUH 二程窄体',
  'CZ货机至LAX', '客机', '客货机', '窄体', '货机', '全货机',
  'D1245宽体', 'D12346宽体',
]) {
  const parsed = interpretRemarks(phrase);
  assert.deepEqual(parsed.display, [phrase], `verbatim: ${phrase}`);
  assert.deepEqual(parsed.restrictions, [], `no restriction: ${phrase}`);
  assert.deepEqual(visibleRemarkDisplay(parsed, inquiry), [phrase], `visible: ${phrase}`);
}

// Compound codes are split into their own verbatim fragments, no dangling separators.
assert.deepEqual(interpretRemarks('D136货机+D146宽体').display, ['D136货机', 'D146宽体']);
assert.deepEqual(interpretRemarks('D13456宽体& daily窄体').display, ['D13456宽体', 'daily窄体']);

// Weight-limit clause is cut: only the aircraft portion is displayed.
assert.deepEqual(interpretRemarks('窄体机单件限重80KG，可收带电').display, ['可收带电', '窄体机']);
assert.deepEqual(interpretRemarks('窄体机单件限重80KG').display, ['窄体机']);

// False positives: RMB300 must not be read as aircraft code "B300".
assert.deepEqual(interpretRemarks('二程固定制单杂费RMB300/票').display, []);
assert.deepEqual(interpretRemarks('二程固定制单杂费RMB300/票，TRANSSHIPMENT RATES ON EK').display, []);

// Coexists with other passes, original order preserved, restrictions untouched.
assert.deepEqual(interpretRemarks('限散货，不分泡，daily宽体').display, ['限散货', '不分泡', 'daily宽体']);
assert.deepEqual(interpretRemarks('广深交货+1，TAS 二程货机').display,
  ['广深交货+1', 'TAS 二程货机']);

// Existing cargo rules unchanged — aircraft pass is display-only.
assert.deepEqual(interpretRemarks('55分泡；可接第二部分锂电(PI965)').display,
  ['55分泡', '可接第二部分锂电（PI 965）']);
assert.deepEqual(interpretRemarks('可收带电普货/不收温控').display, ['可收带电普货', '不收温控货']);
assert.equal(cargoRemarkMismatch(interpretRemarks('daily宽体'), customerCargoRequirement('普通货物'), inquiry), false);
assert.equal(cargoRemarkMismatch(interpretRemarks('TAS 二程货机'),
  customerCargoRequirement('带锂电池'), inquiry), false);

// End-to-end replay of the 2026-12-10 18:17 MLE inquiry: aircraft notes now surface.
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
    fees_remarks: 'TK-PLUS 限散货，价格仓位单票确认，不分泡', effect_time: '2025-12-06' },
  { company_code: 'MU', line: 'CAN-PVG-MLE', price: '18.50', price_unit: 'CNY/KG',
    weight_grade: '+1000', density: '1:1', fees_remarks: '托盘+2 仓位单询确认 带锂电单询，客机' },
  { company_code: 'EY', line: 'PEK-ICN-MLE', price: '47.70', price_unit: 'CNY/KG',
    weight_grade: '+1000', frequency: 'daily', fees_remarks: 'daily宽体' },
];
const result = await call('tools/call', { name: 'filter_air_quote_result', arguments: {
  destination: 'MLE', piece: 369, gross_weight: 4491.2, volume: 24.858, packing: '纸箱',
  all_content: 'MLE 369CTNS/4491.2KG/24.858CBM',
  snapshot_quotes: quotes, snapshot_expiry_date: '2026-12-13',
} });
const reply = JSON.parse(result.result.content[0].text).customerReply;
assert.match(reply, /备注：[^ \n]*客机/);
assert.match(reply, /备注：[^ \n]*daily宽体/);
assert.match(reply, /\*\*方案 1｜TK　SZX-IST-MLE[^\n]*备注：限散货；不分泡\*\*/);
assert.match(reply, /空运报价｜SZX → MLE/);
console.log('Aircraft remark display: unit tests + MLE replay passed.');
child.kill();
