import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const child = spawn(process.execPath, [fileURLToPath(new URL('./server.mjs', import.meta.url))],
  { stdio: ['pipe', 'pipe', 'pipe'] });
const output = [];
child.stdout.on('data', data => output.push(data.toString()));
const base = { origin: 'SZX', destination: 'FRA', piece: 49, gross_weight: 289,
  volume: 2.13, all_content: 'SZX-FRA,49 CTNS/289 KGS/2.13 CBM',
  snapshot_expiry_date: '2026-12-13' };
const mixedRemark = '重货泡货运价仅适用毛重100KG以上，托盘+2/KG 指定需固定板时效日期的服务+2 注：单件1500KG以上单独确认 不收温控货物';
const quotes = [
  { company_code: 'CA', line: 'SZX-FRA', price: '36.00', price_unit: 'CNY/KG',
    weight_grade: '+300', density: '1<140', bw_infos: '12 截单：前一天18:00', fees_remarks: mixedRemark },
  { company_code: 'CA', line: 'SZX-FRA', price: '37.00', price_unit: 'CNY/KG',
    weight_grade: '+300', density: '1>200', bw_infos: '12 截单：前一天18:00' },
  { company_code: 'D0', line: 'SZX-LEJ-FRA', price: '37.00', price_unit: 'CNY/KG',
    weight_grade: '+300', transfer_fee: 1, min_fee: 100 },
  { company_code: 'HU', line: 'SZX-BRU-FRA', price: '37.50', price_unit: 'CNY/KG',
    weight_grade: '+300' },
  { company_code: 'O3', line: 'SZX-AUH-FRA', price: '43.00', price_unit: 'CNY/KG',
    weight_grade: '+300' },
];
function call(id, snapshot_quotes, extra = {}) {
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
    params: { name: 'filter_air_quote_result', arguments: { ...base, snapshot_quotes, ...extra } } }) + '\n');
}
call('actual', quotes);
const minimumQuotes = [
  { company_code: 'D0', line: 'SZX-LEJ-FRA', price: '30.00', price_unit: 'CNY/KG',
    weight_grade: '+300', transfer_fee: 1, min_fee: 600 },
  { company_code: 'HU', line: 'SZX-BRU-FRA', price: '31.20', price_unit: 'CNY/KG',
    weight_grade: '+300' },
];
call('minimum', minimumQuotes);
call('lowest', minimumQuotes, { snapshot_filter: { lowestOnly: true } });
child.stdin.end();
assert.equal(await new Promise((resolve, reject) => {
  child.on('error', reject); child.on('close', resolve);
}), 0);
const responses = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(responses.find(response => response.id === id).result.content[0].text);
const actual = data('actual');
assert.equal(actual.status, 'quoted');
assert.equal(actual.quotes.length, 5, 'original API rows remain available');
assert.match(actual.customerReply, /方案 1｜CA[^]*36\.00CNY\/KG/);
assert.match(actual.customerReply, /方案 2｜HU[^]*37\.50CNY\/KG/);
assert.match(actual.customerReply, /方案 3｜D0[^]*38\.00CNY\/KG/);
assert.doesNotMatch(actual.customerReply, /方案 4｜|O3，/);
const minimum = data('minimum');
assert.equal(minimum.status, 'quoted');
assert.match(minimum.customerReply, /方案 1｜HU[^]*31\.20CNY\/KG/);
assert.match(minimum.customerReply, /方案 2｜D0[^]*30\.00CNY\/KG\+1\(MIN 600\)/);
assert.match(data('lowest').customerReply, /方案 1｜HU/);
assert.doesNotMatch(data('lowest').customerReply, /D0，|方案 2｜/);
console.log('Displayed-price ordering and mixed cargo remark regression passed.');
