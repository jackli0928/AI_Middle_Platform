import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { buildRules, evaluate, evaluateAll, canonicalCargo } from './transferRules.mjs';
import { extractSlotsFromRemarks } from './transferRemarks.mjs';

// ---- Golden cases: real note -> expected rule -> expected evaluation ----
// Cases are data-driven; adding a new note/variant does not change test logic.
const golden = [
  {
    id: 'deny-cargo-line-match',
    note: '经ORD卡转不收带电的货物null',
    expect: { subject: '带电', action: 'exclude', confidence: 'high' },
    contexts: [
      { name: '带电+同线路', ctx: { cargos: ['带电'], transit: ['ORD'] }, want: { exclude: true } },
      { name: '带电+异线路', ctx: { cargos: ['带电'], transit: ['CDG'] }, want: { exclude: false } },
      { name: '普货+同线路', ctx: { cargos: ['普货'], transit: ['ORD'] }, want: { exclude: false } },
    ],
  },
  {
    id: 'surcharge-cargo-inherited',
    note: '含有锂电池的货物，国外卡车会单独收取610元/票 检查费用null',
    expect: { subject: '锂电', action: 'surcharge', confidence: 'high' },
    contexts: [
      { name: '锂电询价', ctx: { cargos: ['锂电'], transit: [] }, want: { surcharge: ['610元/票'] } },
      { name: '带电询价-覆盖锂电', ctx: { cargos: ['带电'], transit: [] }, want: { surcharge: ['610元/票'] } },
      { name: '普货询价', ctx: { cargos: ['普货'], transit: [] }, want: { surcharge: [] } },
    ],
  },
  {
    id: 'multi-tag-amounts',
    note: '含有锂电池的货物，国外卡车会单独收取610元/票检查费用,红色卡转点Swissport卡车线路T1文件费422元/文件null',
    expect: { subject: '锂电', action: 'surcharge' },
    contexts: [
      { name: '锂电多金额', ctx: { cargos: ['锂电'], transit: [], content: '走Swissport卡车线路' },
        want: { surchargeIncludes: ['610元/票', '422元/文件'] } },
    ],
  },
  {
    // Real note: three fees belong to TWO different conditions. 610 is the
    // lithium/charged cargo fee; 422 and 1.013 are Swissport route/warehouse
    // fees and must be typed 'scope', never attributed to the cargo.
    id: 'mixed-condition-fees',
    note: '含有锂电池的货物，国外卡车会单独收取610元/票 检查费用,红色卡转点Swissport卡车线路T1文件费422元/文件,若要从A地的Swissport仓库到B地的Swissport仓库，但B地是第三方卡车公司运营的，要收取1.013元/公斤的费用null',
    expect: { subject: '锂电', action: 'surcharge' },
    contexts: [
      { name: '带电三费分类-询价提及场景', ctx: { cargos: ['带电'], transit: [], destination: 'MST',
          content: '经Swissport卡转点转运，B地第三方卡车仓库' },
        want: { typeMap: { '610元/票': 'cargo', '422元/文件': 'scope', '1.013元/公斤': 'scope' },
          labels: { '422元/文件': 'Swissport', '1.013元/公斤': 'Swissport' } } },
      { name: '普货只留线路费-询价提及场景', ctx: { cargos: ['普货'], transit: [], destination: 'MST',
          content: '经Swissport卡转点转运' },
        want: { surcharge: ['422元/文件', '1.013元/公斤'] } },
      { name: '带电询价无场景词-仅货型费', ctx: { cargos: ['带电'], transit: ['PKX', 'LHR'],
          destination: 'MST', content: 'CAN-MST，22件，550KG，带电货物' },
        want: { surcharge: ['610元/票'] } },
    ],
  },
  {
    // Real SZX-YYZ note: three INDEPENDENT numbered dimensions. Clause 1 is a
    // transit+cargo deny, clause 2 a cargo surcharge, clause 3 a DESTINATION
    // surcharge. No subject/scene may cross the numbered-clause boundary.
    id: 'numbered-three-dimensions',
    note: '注：1.经ORD卡转不收电子烟 2.含有锂电池的货物，国外卡车会单独收取610元/票检查费用 3. 目的地为加拿大(YYZ/YUL/YVR)收取文件费150/BLnull',
    expect: { action: 'exclude' },
    contexts: [
      { name: '普货到YYZ-仅目的地费', ctx: { cargos: ['普货'], transit: ['ORD'], destination: 'YYZ' },
        want: { surcharge: ['150/BL'] } },
      { name: '普货到AMS-目的地不匹配', ctx: { cargos: ['普货'], transit: ['ORD'], destination: 'AMS' },
        want: { surcharge: [] } },
      { name: '带电到YYZ-货型费加目的地费', ctx: { cargos: ['带电'], transit: ['ORD'], destination: 'YYZ' },
        want: { typeMap: { '610元/票': 'cargo', '150/BL': 'scope' },
          labelHas: { '150/BL': '目的地' },
          feeNames: { '610元/票': '检查费用', '150/BL': '文件费' } } },
      { name: '电子烟经ORD-排除且保留目的地费', ctx: { cargos: ['电子烟'], transit: ['ORD'], destination: 'YYZ' },
        want: { exclude: true, surcharge: ['150/BL'] } },
    ],
  },
  {
    id: 'variant-deny-no-airport',
    note: '不收电子烟null',
    expect: { subject: '电子烟', action: 'exclude', confidence: 'high' },
    contexts: [
      { name: '电子烟询价', ctx: { cargos: ['电子烟'], transit: [] }, want: { exclude: true } },
      { name: '普货询价', ctx: { cargos: ['普货'], transit: [] }, want: { exclude: false } },
    ],
  },
  {
    id: 'low-confidence-notice',
    note: '延误通知，须在截关前送达null',
    expect: { action: 'notice' },
    contexts: [
      { name: '提示不排除不收费', ctx: { cargos: ['普货'], transit: [] }, want: { exclude: false, surcharge: [] } },
    ],
  },
];

// Phase 1: note -> slots -> rules structure assertions.
for (const g of golden) {
  const extracted = extractSlotsFromRemarks(g.note);
  assert.equal(extracted.cleaned.includes('null'), false, `${g.id}: trailing null stripped`);
  const built = buildRules(g.note);
  const matching = built.rules.find(r => r.action === g.expect.action);
  assert.ok(matching, `${g.id}: expected rule action ${g.expect.action}, got ${built.rules.map(r => r.action).join(',')}`);
  if (g.expect.subject)
    assert.equal(matching.condition.cargo, g.expect.subject, `${g.id}: subject canonical`);
  if (g.expect.confidence)
    assert.equal(matching.confidence, g.expect.confidence, `${g.id}: confidence`);
}

// Phase 2: rule + context -> evaluation assertions.
for (const g of golden) {
  const built = buildRules(g.note);
  for (const c of g.contexts) {
    const outcome = evaluateAll(g.note, c.ctx);
    if (c.want.exclude !== undefined)
      assert.equal(outcome.exclude, c.want.exclude, `${g.id}/${c.name}: exclude`);
    if (c.want.surcharge !== undefined)
      assert.deepEqual(outcome.surcharge, c.want.surcharge, `${g.id}/${c.name}: surcharge`);
    if (c.want.surchargeIncludes)
      for (const amount of c.want.surchargeIncludes)
        assert.ok(outcome.surcharge.includes(amount), `${g.id}/${c.name}: includes ${amount}`);
    if (c.want.typeMap)
      for (const [amount, type] of Object.entries(c.want.typeMap)) {
        const item = outcome.surchargeItems.find(i => i.raw === amount);
        assert.ok(item, `${g.id}/${c.name}: item ${amount} present`);
        assert.equal(item.type, type, `${g.id}/${c.name}: ${amount} typed ${type}`);
      }
    if (c.want.labels)
      for (const [amount, label] of Object.entries(c.want.labels)) {
        const item = outcome.surchargeItems.find(i => i.raw === amount);
        assert.equal(item.label, label, `${g.id}/${c.name}: ${amount} labelled ${label}`);
      }
    if (c.want.labelHas)
      for (const [amount, fragment] of Object.entries(c.want.labelHas)) {
        const item = outcome.surchargeItems.find(i => i.raw === amount);
        assert.ok(item && item.label.includes(fragment),
          `${g.id}/${c.name}: ${amount} label contains ${fragment}`);
      }
    if (c.want.feeNames)
      for (const [amount, feeName] of Object.entries(c.want.feeNames)) {
        const item = outcome.surchargeItems.find(i => i.raw === amount);
        assert.equal(item?.feeName, feeName,
          `${g.id}/${c.name}: ${amount} fee name is ${feeName}`);
      }
  }
}

// Phase 3: evaluate() is pure and tolerates missing fields.
assert.deepEqual(evaluate(null, {}), { exclude: false, surcharge: [], surchargeItems: [], explain: [], confidence: undefined }, 'null rule tolerated');
const rule = buildRules('经ORD卡转不收带电null').rules[0];
const snapshot = JSON.stringify(rule);
evaluate(rule, { cargos: ['带电'], transit: ['ORD'] });
assert.equal(JSON.stringify(rule), snapshot, 'evaluate does not mutate rule');
assert.equal(canonicalCargo(['含锂电池']), '锂电', 'specific cargo wins over broad token');

// ---- Integration: MCP server applies rule exclusion end-to-end ----
const server = fileURLToPath(new URL('./server.mjs', import.meta.url));
const preload = pathToFileURL(fileURLToPath(new URL('./capture-fetch.mjs', import.meta.url))).href;
const child = spawn(process.execPath, ['--import', preload, server], {
  env: { ...process.env, AIR_QUOTE_PL_KEY: 'diagnostic-only' }, stdio: ['pipe', 'pipe', 'pipe'],
});
const output = [];
child.stdout.on('data', d => output.push(d.toString()));
const snapshotQuotes = [
  { company_code: 'CZ', line: 'CAN-ORD-MST', price: '34.79', price_unit: 'CNY/KG', weight_grade: '+1000',
    tran_remarks: '经ORD卡转不收带电的货物null' },
  { company_code: 'TK', line: 'CAN-IST-MST', price: '40', price_unit: 'CNY/KG', weight_grade: '+300',
    tran_remarks: '经CDG转运null' },
  { company_code: 'QR', line: 'CAN-DOH-MST', price: '42', price_unit: 'CNY/KG', weight_grade: '+300',
    tran_remarks: '含有锂电池的货物，国外卡车会单独收取610元/票 检查费用null' },
];
const call = (id, cargoType, content, quotes = snapshotQuotes, destination = 'MST') => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call',
  params: { name: 'filter_air_quote_result', arguments: { destination, piece: 5, gross_weight: 1000, volume: 6,
    cargo_type: cargoType, all_content: content, snapshot_quotes: quotes, snapshot_filter: {} } } }) + '\n';
child.stdin.write(call('battery', '带电', '带电货物到MST'));
child.stdin.write(call('general', '普货', '普货到MST'));
child.stdin.write(call('lithium', '锂电', '锂电货物到MST'));
// Mixed-condition note: cargo fee + two Swissport route fees.
const mixedNote = '含有锂电池的货物，国外卡车会单独收取610元/票 检查费用,红色卡转点Swissport卡车线路T1文件费422元/文件,若要从A地的Swissport仓库到B地的Swissport仓库，但B地是第三方卡车公司运营的，要收取1.013元/公斤的费用null';
const mixedQuotes = [{ company_code: 'CZ', line: 'CAN-PKX-MST', price: '28', price_unit: 'CNY/KG',
  weight_grade: '+500', tran_remarks: mixedNote }];
// Same note, different inquiry scenes: scene fees must be gated by whether
// the inquiry text actually touches the warehouse/card-transfer scene.
child.stdin.write(call('mixed-battery', '带电', '经Swissport卡转点转运，带电货物到MST', mixedQuotes));
child.stdin.write(call('mixed-general', '普货', '经Swissport卡转点转运，普货到MST', mixedQuotes));
child.stdin.write(call('mixed-battery-noscene', '带电', 'CAN-MST，22件，550KG，带电货物', mixedQuotes));
// Real SZX-YYZ note with three numbered dimensions. Destination fee 150/BL
// must show on a YYZ inquiry even though YYZ is the terminal, not a transit.
const yyzNote = '注：1.经ORD卡转不收电子烟 2.含有锂电池的货物，国外卡车会单独收取610元/票检查费用 3. 目的地为加拿大(YYZ/YUL/YVR)收取文件费150/BLnull';
const yyzQuotes = [{ company_code: 'CZ', line: 'SZX-ORD-YYZ', price: '60.00', price_unit: 'CNY/KG',
  weight_grade: '+500', tran_remarks: yyzNote }];
child.stdin.write(call('yyz-general', '普货', 'SZX-YYZ货物到YYZ', yyzQuotes, 'YYZ'));
child.stdin.write(call('yyz-ams', '普货', 'SZX-AMS货物到AMS', yyzQuotes, 'AMS'));
child.stdin.write(call('yyz-charged', '带电', 'SZX-YYZ带电货物到YYZ', yyzQuotes, 'YYZ'));
child.stdin.end();
const exitCode = await new Promise((resolve, reject) => { child.on('error', reject); child.on('close', resolve); });
assert.equal(exitCode, 0);
const replies = output.join('').trim().split('\n').map(JSON.parse);
const data = id => JSON.parse(replies.find(r => r.id === id).result.content[0].text);
const batteryReply = data('battery').customerReply || '';
const generalReply = data('general').customerReply || '';
const lithiumReply = data('lithium').customerReply || '';
assert.ok(batteryReply.includes('未展示') || data('battery').status === 'no_quotes',
  'battery inquiry excludes ORD-denied rate');
assert.ok(generalReply.includes('CZ'), 'general inquiry keeps ORD rate');

// Display gating: show transfer note only on a confirmed match; omit otherwise.
// 带电覆盖锂电: the battery inquiry DOES match the lithium surcharge rule and
// shows the concise summary, never the verbatim note. Unmatched notes (general
// inquiry) are omitted entirely with no verbatim fallback.
assert.ok(batteryReply.includes('610元/票') && batteryReply.includes('加收'),
  'battery inquiry shows matched lithium surcharge summary (带电覆盖锂电)');
assert.ok(!batteryReply.includes('锂电池的货物'),
  'matched surcharge shows summary, not verbatim text');
assert.ok(!generalReply.includes('中转备注'),
  'general inquiry omits transfer notes that do not match general cargo');
// The lithium inquiry must show the concise surcharge summary.
assert.ok(lithiumReply.includes('610元/票') && lithiumReply.includes('加收'),
  'lithium inquiry shows concise matched surcharge summary');
assert.ok(!lithiumReply.includes('若要从A地'),
  'matched surcharge displays summary, not full verbatim note');

// Mixed-condition display: cargo fee labelled by cargo, route fees labelled by
// scene; the two Swissport fees are never presented as a 带电 surcharge.
const mixedBatteryReply = data('mixed-battery').customerReply || '';
const mixedGeneralReply = data('mixed-general').customerReply || '';
assert.ok(mixedBatteryReply.includes('带电加收 检查费用610元/票'),
  'mixed note: cargo fee shown with its fee name under 带电加收');
assert.ok(mixedBatteryReply.includes('Swissport条件') && mixedBatteryReply.includes('文件费422元/文件')
  && mixedBatteryReply.includes('1.013元/公斤'),
  'mixed note: route fees shown with Swissport label and fee name');
assert.ok(!mixedBatteryReply.includes('带电加收 检查费用610元/票、文件费422元/文件'),
  'mixed note: route fees not merged into cargo surcharge');
assert.ok(mixedGeneralReply.includes('Swissport条件') && mixedGeneralReply.includes('文件费422元/文件'),
  'mixed note: general inquiry keeps route-conditioned fees with fee name');
assert.ok(!mixedGeneralReply.includes('610元/票') && !mixedGeneralReply.includes('带电加收'),
  'mixed note: general inquiry does not show cargo surcharge');
// Scene gating: the same note shows ONLY the cargo fee when the inquiry text
// never touches the Swissport warehouse/card-transfer scene.
const mixedNosceneReply = data('mixed-battery-noscene').customerReply || '';
assert.ok(mixedNosceneReply.includes('带电加收 检查费用610元/票'),
  'scene gate: cargo fee still shown when inquiry has no scene words');
assert.ok(!mixedNosceneReply.includes('422元/文件') && !mixedNosceneReply.includes('1.013元/公斤')
  && !mixedNosceneReply.includes('Swissport'),
  'scene gate: route-scene fees suppressed when inquiry never touches the scene');

// Numbered three-dimension note: a destination fee is shown on a YYZ inquiry
// (YYZ is the terminal, not a transit), suppressed on a non-matching AMS
// inquiry, and the cargo fee never leaks into a general inquiry.
const yyzGeneralReply = data('yyz-general').customerReply || '';
const yyzAmsReply = data('yyz-ams').customerReply || '';
assert.ok(yyzGeneralReply.includes('150/BL') && yyzGeneralReply.includes('目的地'),
  'YYZ inquiry shows destination-conditioned 150/BL fee');
// Fee name is shown together with the amount, not a bare number.
assert.ok(yyzGeneralReply.includes('文件费150/BL'),
  'YYZ general inquiry shows the fee name 文件费 with 150/BL');
assert.ok(!yyzGeneralReply.includes('610元/票'),
  'YYZ general inquiry does not show the cargo surcharge');
assert.ok(!yyzGeneralReply.includes('null'),
  'YYZ note never leaks literal null');
assert.ok(!yyzAmsReply.includes('150/BL'),
  'AMS inquiry suppresses the Canada-destination fee');
// Cargo fee name ("检查费用") is also carried through into the display.
const yyzCargo = JSON.parse(replies.find(r => r.id === 'yyz-charged').result.content[0].text).customerReply || '';
assert.ok(yyzCargo.includes('检查费用610元/票'),
  'YYZ charged inquiry shows the cargo fee name with its amount');

console.log('Transfer rules: golden cases, purity, scope/cargo/destination gating, numbered-clause isolation, MCP exclusion and display gating passed.');
