import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';

const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const preload = pathToFileURL(fileURLToPath(new URL('./capture-fetch.mjs', import.meta.url))).href;
const child = spawn(process.execPath, ['--import', preload, server], {
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'diagnostic-only' }, stdio: ['pipe', 'pipe', 'pipe'],
});
const output = [];
const requests = [];
child.stdout.on('data', data => output.push(data.toString()));
child.stderr.on('data', data => requests.push(data.toString()));
const base = { origin: 'PVG', destination: 'FRA', piece: 49, gross_weight: 289,
  volume: 2.13, all_content: 'PVG-FRA 49 CTNS/289 KGS/2.13 CBM' };
const quotes = [
  { company_code: 'PO', line: 'PVG-LEJ-FRA', price: '39', price_unit: 'CNY/KG',
    weight_grade: '+300', density: '1:300', transfer_fee: '1', min_fee: '600',
    fees_remarks: '10方以内 55分泡' },
  { company_code: 'EK', line: 'PVG-DXB-FRA', price: '41', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'QR', line: 'PVG-DOH-FRA', price: '42', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'LH', line: 'PVG-FRA', price: '43', price_unit: 'CNY/KG', weight_grade: '+300' },
];
for (const [id, snapshot_filter] of [
  ['all', undefined],
  ['lh', { includeAirlines: ['LH'], excludeAirlines: [], lowestOnly: false }],
  ['route', { includeAirlines: [], excludeAirlines: [], includeRoutes: ['PVG-LEJ-FRA'] }],
  ['missing', { includeAirlines: ['CV', 'AF'], excludeAirlines: [], lowestOnly: false }],
  ['lowest', { includeAirlines: [], excludeAirlines: [], lowestOnly: true }],
]) child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
  params: { name: 'filter_air_quote_result', arguments: { ...base, snapshot_quotes: quotes,
    snapshot_expiry_date: '2026-12-12', ...(snapshot_filter && { snapshot_filter }) } } }) + '\n');
child.stdin.end();
assert.equal(await new Promise((resolve, reject) => {
  child.on('error', reject); child.on('close', resolve);
}), 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(reply => reply.id === id).result.content[0].text);
assert.equal(requests.join('').trim(), '', 'snapshot filtering must not call upstream');
assert.doesNotMatch(data('all').customerReply, /PVG-FRA.*LH/u,
  'fourth plan is absent from initial display');
assert.equal(data('all').quotes.length, 4, 'all API rows remain in snapshot');
assert.match(data('lh').customerReply, /方案 1｜LH/u,
  'previously hidden API row is available in second selection');
assert.doesNotMatch(data('lh').customerReply, /方案 2｜|PO，/u);
assert.equal(data('lh').quotes.length, 4, 'selected reply does not narrow stored raw rows');
assert.match(data('route').customerReply, /方案 1｜PO/u);
assert.doesNotMatch(data('route').customerReply, /方案 2｜|LH，/u);
assert.equal(data('missing').status, 'no_quotes');
assert.equal(data('missing').quotes.length, 4);
assert.match(data('lowest').customerReply, /方案 1｜PO/u);
assert.match(data('lowest').customerReply, /10方以内，55分泡/u);
assert.match(data('lowest').customerReply, /MIN 600/u);
assert.doesNotMatch(data('lowest').customerReply, /方案 2｜/u);
console.log('Saved quote selection: raw rows, MCP rendering and no upstream requests passed.');
