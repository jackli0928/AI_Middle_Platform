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
const base = { destination: 'SIN', piece: 3, gross_weight: 750, volume: 5.63,
  all_content: 'transit-test SZX-SIN 3件750kg5.63方' };
const filters = {
  tpe: { include: ['TPE'], exclude: [], includeMode: 'any' },
  avoidDoh: { include: [], exclude: ['DOH'], includeMode: 'any' },
  either: { include: ['TPE', 'DOH'], exclude: [], includeMode: 'any' },
  both: { include: ['TPE', 'DOH'], exclude: [], includeMode: 'all' },
  none: { include: ['HKG'], exclude: [], includeMode: 'any' },
  invalid: { include: ['TPE'], exclude: ['TPE'], includeMode: 'any' },
};
for (const [id, transit_filter] of Object.entries(filters))
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
    params: { name: 'get_air_quote', arguments: { ...base, transit_filter } } }) + '\n');
child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 'saved', method: 'tools/call',
  params: { name: 'filter_air_quote_result', arguments: { ...base,
    transit_filter: filters.tpe, snapshot_expiry_date: '2026-12-10', snapshot_quotes: [
      { company_code: 'BR', line: 'SZX-TPE-SIN', price: '40.5', weight_grade: '+300' },
      { company_code: 'QR', line: 'SZX-DOH-SIN', price: '41', weight_grade: '+300' },
    ] } } }) + '\n');
child.stdin.end();
const exitCode = await new Promise((resolve, reject) => { child.on('error', reject); child.on('close', resolve); });
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const requestBodies = captures.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(reply => reply.id === id).result.content[0].text);
assert.equal(requestBodies.length, 5, 'invalid local filter must not call upstream');
assert.ok(requestBodies.every(request => !Object.hasOwn(request, 'transit_filter')));
assert.equal(data('tpe').status, 'quoted');
assert.equal(data('tpe').localFilter.matched, 2);
assert.equal(data('tpe').localFilter.unknownRoutes, 1);
assert.match(data('tpe').customerReply, /SZX-TPE-SIN/);
assert.doesNotMatch(data('tpe').customerReply, /SZX-DOH-SIN|SZX-SIN/);
assert.equal(data('tpe').quotes.length, 5, 'raw upstream result is retained');
assert.equal(data('avoidDoh').localFilter.matched, 2);
assert.match(data('avoidDoh').customerReply, /SZX-TPE-SIN|SZX-SIN/);
assert.doesNotMatch(data('avoidDoh').customerReply, /SZX-DOH-SIN|SZX-TPE-DOH-SIN/);
assert.equal(data('either').localFilter.matched, 3);
assert.equal(data('both').localFilter.matched, 1);
assert.match(data('both').customerReply, /SZX-TPE-DOH-SIN/);
assert.equal(data('none').status, 'no_quotes');
assert.match(data('none').customerReply, /没有可确认符合中转点要求的方案/);
assert.equal(data('none').quotes.length, 5);
assert.equal(data('invalid').status, 'invalid_arguments');
assert.equal(data('saved').status, 'quoted');
assert.match(data('saved').customerReply, /SZX-TPE-SIN/);
assert.doesNotMatch(data('saved').customerReply, /SZX-DOH-SIN/);
assert.equal(data('saved').defaultExpiryDate, '2026-12-10');
console.log('MCP transit filtering: include, exclude, any/all, unknown route, no match and raw-data boundaries passed.');
