import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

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

const inquiry = { destination: 'MLE', piece: 369, gross_weight: 4491.2, volume: 24.858,
  packing: '纸箱', all_content: 'MLE 369CTNS/4491.2KG/24.858CBM',
  snapshot_expiry_date: '2026-12-13' };
async function render(snapshot_quotes, extra = {}) {
  const res = await call('tools/call', { name: 'filter_air_quote_result',
    arguments: { ...inquiry, snapshot_quotes, ...extra } });
  const data = JSON.parse(res.result.content[0].text);
  return { status: data.status, reply: data.customerReply };
}

// The 12 raw quotes from the 2026-12-10 18:17 MLE inquiry (display fields verbatim).
const mleQuotes = [
  { company_code: 'TK', line: 'SZX-IST-MLE', price: '102.50', price_unit: 'CNY/KG', weight_grade: '+1000',
    cw_type: '散货', frequency: 'DAILY', bw_infos: '12  截单：前一天20:00',
    fees_remarks: 'TK-PLUS 限散货，价格仓位单票确认，不分泡', effect_time: '2025-12-06' },
  { company_code: 'HU', line: 'PKX-MLE', price: '15.50', price_unit: 'CNY/KG', weight_grade: '+1000',
    fees_remarks: '直飞', effect_time: '2026-12-04' },
  { company_code: 'JD', line: 'PKX-MLE', price: '17.00', price_unit: 'CNY/KG', weight_grade: '+1000',
    frequency: 'd357', fees_remarks: '二程固定制单杂费RMB300/票', effect_time: '2026-12-04' },
  { company_code: 'MU', line: 'CAN-PVG-MLE', price: '18.50', price_unit: 'CNY/KG', weight_grade: '+1000',
    density: '1:1', fees_remarks: '托盘+2 仓位单询确认 带锂电单询，客机', effect_time: '2026-12-11' },
  { company_code: 'MU', line: 'CAN-PVG-MLE', price: '20.50', price_unit: 'CNY/KG', weight_grade: '+1000',
    density: '1:1', cw_type: '优选', fees_remarks: '托盘+2     仓位单询确认 带锂电单询,客机', effect_time: '2026-12-11' },
  { company_code: 'QR', line: 'CAN-DOH-MLE', price: '25.00', price_unit: 'CNY/KG', weight_grade: '+1000',
    fees_remarks: '重货：1：300 -1/K，1：500 -2/K 前置仓0.5MIN150 带锂电单询', effect_time: '2026-09-22' },
  { company_code: 'QR', line: 'CKG-DOH-MLE', price: '26.00', price_unit: 'CNY/KG', weight_grade: '+1000',
    frequency: 'DAILY', fees_remarks: '1:300 -2 泡货 1:130以下表价+3 5/5，交重庆价格，备注为N/Y点的全部为BSA点，非BSA单点确认，N', effect_time: '2026-12-02' },
  { company_code: 'QR', line: 'CKG-DOH-MLE', price: '26.00', price_unit: 'CNY/KG', weight_grade: '+1000',
    frequency: 'DAILY', fees_remarks: '重货:1>300-2/KG，1>500-3/KG，泡货:分半，1<130以下+3/KG，交重庆价格，备注为N/Y点的全部为BSA点，非BSA单点确认，广深交货+1 带电单询，N', effect_time: '2026-12-07' },
  { company_code: 'QR', line: 'PVG-DOH-MLE', price: '29.50', price_unit: 'CNY/KG', weight_grade: '+1000',
    density: '1：1', fees_remarks: '平拖+2', effect_time: '2026-12-01' },
  { company_code: 'EY', line: 'PEK-ICN-MLE', price: '47.70', price_unit: 'CNY/KG', weight_grade: '+1000',
    frequency: 'daily', fees_remarks: 'daily宽体', effect_time: '2026-12-04' },
  { company_code: 'QR', line: 'CAN-DOH-MLE', price: '54.00', price_unit: 'CNY/KG', weight_grade: '+1000',
    cw_type: '散箱', fees_remarks: 'QR 优选价格 限散箱 价格仓位单询确认，优选价格', effect_time: '2026-06-24' },
  { company_code: 'EK', line: 'PVG-DXB-MLE', price: '单询', price_unit: 'CNY/KG', weight_grade: '+1000',
    density: '1:1', cw_type: '托盘/散货', frequency: 'EK daily',
    fees_remarks: '能接第二部分锂电，第一部分单询', effect_time: '2026-12-01' },
];

const full = await render(mleQuotes);
assert.equal(full.status, 'quoted');
// On-request row is now shown with the prompt, ranked after the numeric PVG rate.
assert.match(full.reply, /\*\*方案 2｜EK　PVG-DXB-MLE[^\n]*\*\*[ \t]*\nEK，\+1000，1:1，\*\*此线路价格请单询站点航线！\*\*/);
assert.match(full.reply, /\*\*方案 1｜QR　PVG-DOH-MLE[^\n]*\*\*[ \t]*\nQR，\+1000，1：1，\*\*29\.50CNY\/KG\*\*/);
assert.equal((full.reply.match(/此线路价格请单询站点航线！/gu) ?? []).length, 1);
// All other plans unchanged: origin count, numbering and the packaging remark still apply.
assert.equal((full.reply.match(/\*\*空运报价｜/gu) ?? []).length, 6);
assert.match(full.reply, /\*\*方案 1｜TK　SZX-IST-MLE[^\n]*备注：限散货；不分泡\*\*/);
assert.match(full.reply, /\*\*方案 2｜QR　CAN-DOH-MLE[^\n]*\*\*[\s\S]*?备注：限散箱/);
assert.match(full.reply, /\*\*方案 1｜QR　CKG-DOH-MLE[^\n]*\*\*[\s\S]*?备注：广深交货\+1/);
assert.match(full.reply, /以上为参考报价/);

// Only an on-request quote: still a normal quoted reply, not a no-quote fallback.
const onlyOnRequest = await render([
  { company_code: 'EK', line: 'PVG-DXB-MLE', price: '单询', price_unit: 'CNY/KG', weight_grade: '+1000' },
]);
assert.equal(onlyOnRequest.status, 'quoted');
assert.match(onlyOnRequest.reply, /此线路价格请单询站点航线！/);

// Other non-numeric prices are still excluded; numeric ones remain unaffected.
const mixed = await render([
  { company_code: 'XX', line: 'PVG-DXB-MLE', price: '待确认', price_unit: 'CNY/KG', weight_grade: '+1000' },
  { company_code: 'YY', line: 'PVG-DXB-MLE', price: '50.00', price_unit: 'CNY/KG', weight_grade: '+1000' },
]);
assert.equal(mixed.status, 'quoted');
assert.doesNotMatch(mixed.reply, /待确认/);
assert.match(mixed.reply, /50\.00CNY\/KG/);
assert.doesNotMatch(mixed.reply, /此线路价格请单询站点航线/);

console.log('On-request price display: MLE replay, ranking and filter-boundary checks passed.');
child.kill();
