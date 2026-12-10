import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';

const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const preload = pathToFileURL(fileURLToPath(new URL('./capture-fetch.mjs', import.meta.url))).href;
const child = spawn(process.execPath, ['--import', preload, server], {
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'diagnostic-only' }, stdio: ['pipe', 'pipe', 'pipe'],
});
const output = [];
const captures = [];
child.stdout.on('data', data => output.push(data.toString()));
child.stderr.on('data', data => captures.push(data.toString()));
const base = { origin: 'PVG', destination: 'FRA', piece: 49, gross_weight: 400, volume: 4.13,
  all_content: 'PVG-FRA 49 CTNS/400 KGS/4.13 CBM 直飞或者从LEJ中转，美元报价' };
const route_options = [
  { kind: 'direct', include: [], exclude: [], includeMode: 'any' },
  { kind: 'transit', include: ['LEJ'], exclude: [], includeMode: 'any' },
];
const snapshot_quotes = [
  { company_code: 'LH', line: 'PVG-FRA', price: '43', price_unit: 'USD/KG', weight_grade: '+300' },
  { company_code: 'PO', line: 'PVG-LEJ-FRA', price: '39', price_unit: 'USD/KG', weight_grade: '+300', fees_remarks: '5方以内55分泡' },
  { company_code: 'HU', line: 'PVG-BRU-FRA', price: '40', price_unit: 'USD/KG', weight_grade: '+300' },
  { company_code: 'EK', line: 'PVG-DXB-FRA', price: '41', price_unit: 'CNY/KG', weight_grade: '+300' },
  { company_code: 'ZZ', line: '航程不明', price: '35', price_unit: 'USD/KG', weight_grade: '+300' },
];
function call(id, name, args) {
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
    params: { name, arguments: args } }) + '\n');
}
call('saved', 'filter_air_quote_result', { ...base, route_options, currency_filter: 'USD',
  snapshot_quotes, snapshot_expiry_date: '2026-12-12' });
call('no-route', 'filter_air_quote_result', { ...base, route_options: [route_options[0],
  { kind: 'transit', include: ['DOH'] }], snapshot_quotes: snapshot_quotes.slice(2) });
call('no-currency', 'filter_air_quote_result', { ...base, route_options, currency_filter: 'EUR', snapshot_quotes });
call('single', 'filter_air_quote_result', { ...base, transit_filter: { include: ['LEJ'], exclude: [] }, snapshot_quotes });
call('api', 'get_air_quote', { ...base, route_options, currency_filter: 'USD',
  all_content: 'transit-test SZX-SIN 3件750kg5.63方' });
child.stdin.end();
const exitCode = await new Promise((resolve, reject) => {
  child.on('error', reject); child.on('close', resolve);
});
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(reply => reply.id === id).result.content[0].text);
assert.equal(data('saved').status, 'quoted');
assert.equal(data('saved').quotes.length, 5);
assert.equal(data('saved').localFilter.matched, 2);
assert.match(data('saved').customerReply, /PVG-FRA/);
assert.match(data('saved').customerReply, /PVG-LEJ-FRA/);
assert.doesNotMatch(data('saved').customerReply, /PVG-BRU-FRA|PVG-DXB-FRA|航程不明/);
assert.equal(data('no-route').status, 'no_quotes');
assert.equal(data('no-currency').status, 'no_quotes');
assert.equal(data('single').status, 'quoted');
assert.match(data('single').customerReply, /PVG-LEJ-FRA/);
assert.doesNotMatch(data('single').customerReply, /PVG-FRA|PVG-BRU-FRA/);
assert.equal(data('api').status, 'no_quotes');
const requests = captures.join('').trim().split('\n').map(JSON.parse);
assert.equal(requests.length, 1);
assert.ok(!Object.hasOwn(requests[0], 'route_options') && !Object.hasOwn(requests[0], 'currency_filter'));
console.log('MCP route alternatives, currency, raw snapshot and legacy transit boundaries passed.');
