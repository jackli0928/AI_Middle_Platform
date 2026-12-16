import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { parseTransferRemarks, matchesTransferFilter, parseAmounts, parseThreshold,
  feeNameNear, TRANSFER_TAGS, TRANSFER_CARGOS } from './transferRemarks.mjs';

// --- Unit: fee-name extraction, incl. verbs absorbed mid-phrase ---
// A verb may sit in the middle of the matched noun phrase; strip through the
// last verb so scene words never leak into the displayed fee name.
assert.equal(feeNameNear('经AMS卡转另收操作费95元/票', '95元/票'), '操作费');
assert.equal(feeNameNear('若从Swissport仓库交货需付服务费422元/文件', '422元/文件'), '服务费');
assert.equal(feeNameNear('经CargoSpot卡转点要收卡车费280元/票', '280元/票'), '卡车费');
assert.equal(feeNameNear('经FRA卡车中转点需要付南航文件费350元/票', '350元/票'), '南航文件费');
// Single-character 加/另 are NOT verbs: "附加费" stays intact, bare "另收费" is vague.
assert.equal(feeNameNear('另收附加费200元/票', '200元/票'), '附加费');
assert.equal(feeNameNear('另收费100元/票', '100元/票'), '');

// --- Unit: cleaning, multi-tag, structured amounts (real upstream samples) ---
const s1 = '含有锂电池的货物，国外卡车会单独收取610元/票 检查费用,红色卡转点Swissport卡车线路T1文件费422元/文件,若要从A地的Swissport仓库到B地的Swissport仓库，但B地是第三方卡车公司运营的，要收取1.013元/公斤的费用。null';
const p1 = parseTransferRemarks(s1);
assert.equal(p1.cleaned.includes('null'), false, 'trailing literal null stripped');
assert.ok(p1.tags.includes('CARGO') && p1.tags.includes('FEE') && p1.tags.includes('ROUTE'),
  'one narrative note carries multiple tags');
assert.ok(p1.cargos.includes('锂电'), 'cargo entity extracted');
const amounts1 = p1.amounts.map(a => a.raw);
assert.ok(amounts1.includes('610元/票') && amounts1.includes('422元/文件') && amounts1.includes('1.013元/公斤'),
  `decimal amount not broken by list-splitting: ${amounts1}`);
assert.deepEqual(parseAmounts('USD 500/票 RMB300元')[0],
  { value: 500, currency: 'USD', unit: '', per: '票', raw: 'USD 500/票' }, 'structured currency/value/unit');
assert.equal(parseThreshold('1500KG起收 +4/KG')?.value, 1500, 'threshold extracted');
assert.equal(parseThreshold('400KG以下的货物')?.side, '以下', 'threshold side extracted');

// --- Unit: restriction tag without cargo applicability side effects ---
const p2 = parseTransferRemarks('经ORD卡转不收电子烟 2.含有锂电池的货物，国外卡车收取610元/票检查费用null');
assert.ok(p2.tags.includes('RESTRICTION') && p2.cargos.includes('电子烟'),
  'restriction + cargo entity both captured as tags only');
assert.equal(p2.segments[0].restriction, '不收', 'restriction phrase retained verbatim');

// --- Unit: three-dimension filter (OR within, AND across) ---
const f = { categories: ['FEE'], cargos: ['锂电'] };
assert.equal(matchesTransferFilter(p1, f), true, 'FEE AND 锂电 both match');
assert.equal(matchesTransferFilter(p1, { categories: ['RESTRICTION'] }), false, 'no restriction in s1');
assert.equal(matchesTransferFilter(p2, { keywords: ['电子烟'] }), true, 'keyword match');
assert.equal(matchesTransferFilter(p2, { keywords: ['不存在的词'] }), false, 'keyword miss');
assert.equal(matchesTransferFilter(p1, {}), true, 'empty filter matches all');
assert.ok(TRANSFER_TAGS.includes('SURCHARGE') && TRANSFER_CARGOS.includes('危险品'), 'exported enums');

// --- Integration: schema + live filtering via MCP server (no upstream call) ---
const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const preload = pathToFileURL(fileURLToPath(new URL('./capture-fetch.mjs', import.meta.url))).href;
const child = spawn(process.execPath, ['--import', preload, server], {
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'diagnostic-only' }, stdio: ['pipe', 'pipe', 'pipe'],
});
const output = [];
child.stdout.on('data', data => output.push(data.toString()));
const snapshot = [
  { company_code: 'CZ', line: 'CAN-PKX-LHR-MST', price: '34.79', price_unit: 'CNY/KG', weight_grade: '+1000',
    fees_remarks: '不分泡', tran_remarks: '经ORD卡转不收电子烟 2.含锂电池收取610元/票检查费null' },
  { company_code: 'TK', line: 'CAN-IST-MST', price: '40', price_unit: 'CNY/KG', weight_grade: '+300',
    fees_remarks: '可收锂电', tran_remarks: '经CDG转运null' },
  { company_code: 'QR', line: 'CAN-DOH-MST', price: '42', price_unit: 'CNY/KG', weight_grade: '+300',
    fees_remarks: '', tran_remarks: '' },
];
const base = { destination: 'MST', piece: 5, gross_weight: 1000, volume: 6,
  all_content: '广州到MST报价', snapshot_quotes: snapshot };
const cases = {
  all: {}, restrict: { transferCategories: ['RESTRICTION'] }, lithium: { transferCargos: ['锂电'] },
  ecig: { transferKeywords: ['电子烟'] }, fee_and_lithium: { transferCategories: ['FEE'], transferCargos: ['锂电'] },
};
for (const [id, extra] of Object.entries(cases))
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
    params: { name: 'filter_air_quote_result', arguments: { ...base, snapshot_filter: extra } } }) + '\n');
child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 'schema', method: 'tools/list', params: {} }) + '\n');
child.stdin.end();
const exitCode = await new Promise((resolve, reject) => { child.on('error', reject); child.on('close', resolve); });
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(reply => reply.id === id).result.content[0].text);
const plans = id => (data(id).customerReply.match(/\*\*方案 \d+/g) || []).length;
assert.equal(plans('all'), 3, 'no dimension keeps all');
assert.equal(plans('restrict'), 1, 'category dimension');
assert.equal(plans('lithium'), 1, 'cargo dimension');
assert.equal(plans('ecig'), 1, 'keyword dimension');
assert.equal(plans('fee_and_lithium'), 1, 'AND across dimensions');
const sf = replies.find(r => r.id === 'schema').result.tools
  .find(t => t.name === 'filter_air_quote_result').inputSchema.properties.snapshot_filter.properties;
assert.deepEqual(sf.transferCategories.items.enum, TRANSFER_TAGS, 'schema exposes categories');
// Display gating: 普货 inquiry (base has no cargo) does not match lithium surcharge
// or low-confidence transit notes, so no transfer note is shown and no verbatim
// fallback leaks. Literal null is never shown.
assert.ok(!data('all').customerReply.includes('中转备注'), 'unmatched transfer notes are omitted');
assert.ok(!data('all').customerReply.includes('null'), 'literal null never shown');
console.log('Transfer remarks: cleaning, multi-tag, amounts, 3-dimension filter, display gating and schema passed.');
