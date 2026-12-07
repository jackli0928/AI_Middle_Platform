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
const base = { destination: 'SIN', piece: 3, gross_weight: 750, volume: 5.63, all_content: '国航、南航报价' };
for (const [id, method, params] of [
  ['init', 'initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'test', version: '1' } }],
  ['list', 'tools/list', {}],
  ['optional', 'tools/call', { name: 'get_air_quote', arguments: base }],
  ['multi', 'tools/call', { name: 'get_air_quote', arguments: { ...base, company_code: ' ca, CZ,ca ' } }],
  ['invalid', 'tools/call', { name: 'get_air_quote', arguments: { ...base, company_code: 'CA,,CZ' } }],
]) child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
child.stdin.end();
const exitCode = await new Promise((resolve, reject) => { child.on('error', reject); child.on('close', resolve); });
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const requests = captures.join('').trim().split('\n').map(JSON.parse);
assert.equal(replies.length, 5);
const schema = replies.find(x => x.id === 'list').result.tools[0].inputSchema;
assert.equal(schema.properties.company_code.type, 'string');
assert.equal(schema.required.includes('company_code'), false);
assert.equal(requests.length, 2);
assert.equal(requests[0].company_code, null);
assert.equal(requests[1].company_code, 'CA,CZ');
const forwarded = JSON.parse(replies.find(x => x.id === 'multi').result.content[0].text);
assert.equal(forwarded.requestParameters.company_code, requests[1].company_code);
assert.equal(forwarded.requestParameters.destination, requests[1].destination);
const invalid = JSON.parse(replies.find(x => x.id === 'invalid').result.content[0].text);
assert.equal(invalid.status, 'invalid_arguments');
console.log('MCP company_code: optional, multi-code forwarding and invalid-input checks passed.');
