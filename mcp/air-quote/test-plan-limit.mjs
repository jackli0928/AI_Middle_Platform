import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const child = spawn(process.execPath, [server], {
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'diagnostic-only' }, stdio: ['pipe', 'pipe', 'inherit'],
});
const base = { origin: 'PVG', destination: 'FRA', piece: 49, gross_weight: 400, volume: 4.13,
  all_content: 'PVG-FRA 49 CTNS/400 KGS/4.13 CBM' };
// 5 carriers x distinct routes -> 5 plans, no matching bw_infos (no direct/connecting guard).
const snapshot_quotes = [
  { company_code: 'LH', line: 'PVG-FRA', price: '43', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'PO', line: 'PVG-LEJ-FRA', price: '39', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'HU', line: 'PVG-BRU-FRA', price: '40', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'EK', line: 'PVG-DXB-FRA', price: '41', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'ZZ', line: 'PVG-AMS-FRA', price: '42', price_unit: 'CNY/KG', weight_grade: '+300' },
];
const cases = [
  ['default', undefined, 3], ['one', { plan_limit: 1 }, 1],
  ['three', { plan_limit: 3 }, 3], ['five', { plan_limit: 5 }, 5],
  ['all', { plan_limit: 0 }, 5], ['legacy', { lowestOnly: true }, 1],
  ['clamp', { plan_limit: 99 }, 5],
  ['invalid', { plan_limit: -1 }, 0], ['badtype', { plan_limit: '5' }, 0],
];
for (const [id, filter] of cases) {
  const args = { ...base, snapshot_quotes };
  if (filter !== undefined) args.snapshot_filter = filter;
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
    params: { name: 'filter_air_quote_result', arguments: args } }) + '\n');
}
child.stdin.end();
const output = [];
child.stdout.on('data', data => output.push(data.toString()));
const exitCode = await new Promise((resolve, reject) => { child.on('error', reject); child.on('close', resolve); });
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(reply => reply.id === id).result.content[0].text);
const count = id => (data(id).customerReply || '').split('**方案 ').length - 1;
for (const [id, , expected] of cases) {
  assert.equal(count(id), expected, `${id}: expected ${expected} plans`);
  if (expected === 0) assert.equal(data(id).status, 'invalid_arguments');
}
// Default must equal explicit 3; the legacy direct+connecting guard means a
// larger limit is a superset (not a prefix) of the default set.
const routes = id => (data(id).customerReply.match(/\*\*方案 \d+｜[^\n]*/g) || [])
  .map(t => t.match(/PVG-[^\s*]+/)?.[0]).filter(Boolean);
assert.deepEqual(routes('default'), routes('three'));
for (const r of routes('default')) assert.ok(routes('five').includes(r), `${r} missing from 5-plan set`);
for (const r of routes('default')) assert.ok(routes('all').includes(r), `${r} missing from all-plan set`);
console.log('Plan limit: default/1/3/5/all/legacy/clamp/invalid and stable ordering passed.');
