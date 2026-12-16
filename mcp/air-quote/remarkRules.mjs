// Shared narrative-to-rule kernel for quote remarks (L0-L3).
// Physically holds the generic implementation consumed by both transfer
// remarks and price remarks. The two legacy modules re-export from here so
// existing import paths stay stable. No business logic is changed.

const TAGS = ['ROUTE', 'CARGO', 'FEE', 'SURCHARGE', 'RESTRICTION', 'NOTICE'];
const CARGOS = ['锂电', '带电', '电池', '危险品', '电子烟', '普货', '温控', '冷藏', '液体', '粉末', '磁性'];

const tagRules = {
  ROUTE: /转(?:运|飞)?|中转|卡转|经[A-Z]{3}|路径|卡车线路|卡转点|到达站/u,
  CARGO: new RegExp(CARGOS.join('|'), 'u'),
  FEE: /文件费|检查费|操作费|服务费|燃油费|卡车费|车费|进仓费|报关费|清关费|元\s*\/\s*(?:票|文件|公斤|KG)|元\/票|元\/文件/u,
  SURCHARGE: /加收|加：|加:|另收|收取|\+\s*\d|\d+\s*%|起收|以上加|以下加|按.*110%|费用为/u,
  RESTRICTION: /不收|不接|拒收|禁运|不接受|暂不收|仅收|仅接|只收|只接|不承运|不可接/u,
  NOTICE: /延误|通知|知悉|边境|检查|加强|请各位|注意|告知|须在|需在/u,
};

// Structural amount extraction: value + currency + unit + threshold + comparator.
// Handles the observed variety: 610元/票, 422元/文件, 1.013元/公斤, 110%,
// 1500KG起收 +4/KG, 400KG以下 -2, (MIN800).
const amountPattern = /(?<currency>USD|EUR|CNY|RMB|人民币|\$)?\s*(?<value>\d+(?:\.\d+)?)\s*(?<unit>元|美元|美金|%)?(?:\s*\/\s*(?<per>票|文件|公斤|KG|BL))?/gu;
const thresholdPattern = /(?<value>\d+(?:\.\d+)?)\s*(?<unit>KG|KGS|公斤|CBM|方)(?<side>以上|以下|起收|以内)?/gu;

export function parseAmounts(text) {
  const out = [];
  for (const match of text.matchAll(amountPattern)) {
    const g = match.groups || {};
    const value = Number(g.value);
    if (!Number.isFinite(value)) continue;
    // Only keep amounts that carry a money/percent signal or an explicit per-unit.
    if (!g.currency && !g.unit && !g.per) continue;
    out.push({
      value,
      currency: normalizeCurrency(g.currency),
      unit: g.unit || '',
      per: (g.per || '').toUpperCase(),
      raw: match[0].trim(),
    });
  }
  return dedupeByRaw(out);
}

function normalizeCurrency(raw) {
  if (!raw) return '';
  const v = raw.toUpperCase();
  if (v === 'RMB' || v === '人民币' || v === '元') return 'CNY';
  if (v === '$') return 'USD';
  return v;
}

function dedupeByRaw(list) {
  const seen = new Set();
  return list.filter(x => !seen.has(x.raw) && seen.add(x.raw));
}

// Fee name = a Chinese noun phrase ending in 费/费用 adjacent to an amount.
// Generic grammar signal, not a business word list: 文件费, 检查费用, 操作费,
// 报关费... all match by shape. Preceding noun wins; following noun is the
// fallback ("610元/票 检查费用"). Vague "的费用"/"费用" is treated as no name.
const FEE_NOUN = /[\u4e00-\u9fff]{1,6}(?:费用|费)/u;
const VAGUE_FEE = /^(?:的|相关|其他|此|该)?费用$/u;
// Action verbs may be absorbed into a fee noun either at the front ("收取文件费")
// or mid-phrase ("卡转另收操作费", "交货需付服务费"). Strip through the LAST verb
// found anywhere in the matched noun so scene words and verbs never leak into
// the fee name. Single-character fallbacks (加/另) are deliberately excluded:
// "附加费" must stay intact and "另收费" must be treated as a vague name.
const FEE_VERBS = [
  '单独收取', '另行收取', '另外收取', '需要支付', '需要收', '需支付', '须支付',
  '要支付', '需要付', '需付', '须付', '要付', '需收', '须收', '要收',
  '收取', '加收', '另收', '另计', '增收', '补收', '收费', '支付', '缴纳',
];
function stripFeeVerb(name) {
  let cut = -1;
  let length = 0;
  for (const verb of FEE_VERBS) {
    const at = name.lastIndexOf(verb);
    // Prefer the verb ending latest in the phrase; ties keep the first (longest
    // at the same position), so "单独收取" wins over its suffix "收取".
    if (at >= 0 && at + verb.length > cut + length) {
      cut = at;
      length = verb.length;
    }
  }
  return cut >= 0 ? name.slice(cut + length) : name;
}
export function feeNameNear(text, raw) {
  const idx = typeof text === 'string' ? text.indexOf(raw) : -1;
  if (idx < 0 || !raw) return '';
  const before = text.slice(Math.max(0, idx - 12), idx);
  const after = text.slice(idx + raw.length, idx + raw.length + 12);
  const trailing = before.match(new RegExp(`${FEE_NOUN.source}\\s*$`, 'u'));
  const leading = after.match(new RegExp(`^\\s*(${FEE_NOUN.source})`, 'u'));
  let name = (trailing?.[0] || leading?.[1] || '').trim();
  name = stripFeeVerb(name).trim();
  if (name.length < 2 || VAGUE_FEE.test(name)) return '';
  return name;
}

export function parseThreshold(text) {
  for (const match of text.matchAll(thresholdPattern)) {
    const g = match.groups || {};
    if (!g.side) continue;
    return { value: Number(g.value), unit: g.unit.toUpperCase(), side: g.side, raw: match[0].trim() };
  }
  return null;
}

// Cleaning layer: strip trailing literal null/undefined, normalize width, split
// into semantic segments, drop noise. Independent of any specific business word.
export function cleanTransferRemarks(raw) {
  if (typeof raw !== 'string') return '';
  return raw
    .replace(/(?:null|undefined)\s*$/giu, '')
    .trim();
}

// L0: generic clause splitting. Commas are included because narrative transfer
// notes use them as the dominant separator. Thousands separators (1,013) and
// decimals are protected before splitting so amounts never break apart.
const THOUSANDS_GUARD = '\u0000';
export function splitSegments(cleaned) {
  if (!cleaned) return [];
  return cleaned
    .normalize('NFKC')
    .replace(/(?<=\d),(?=\d{3}(?!\d))/gu, THOUSANDS_GUARD)
    .split(/[\r\n。；;，,]|(?<=\S)(?=\d{1,2}[.、](?!\d)\s*\S)/u)
    .map(s => s.trim().replace(/^\d{1,2}[.、](?!\d)\s*/u, '').trim())
    .map(s => s.replaceAll(THOUSANDS_GUARD, ','))
    .filter(s => s.length > 1 && !/^注[：:]?$/.test(s));
}

// L0b: numbered clauses ("1. ... 2. ... 3. ...") are INDEPENDENT condition
// dimensions. Each ordinal is a hard boundary: no cargo subject or scene may
// propagate across it. Commas only split inside one clause for local discourse
// (e.g. "含锂电池的货物，收取610元/票" stays one dimension). This is a generic
// list-structure signal, independent of any business vocabulary.
export function splitClauses(cleaned) {
  if (!cleaned) return [];
  const guarded = cleaned.normalize('NFKC').replace(/(?<=\d),(?=\d{3}(?!\d))/gu, THOUSANDS_GUARD);
  // Insert a boundary before an ordinal that follows whitespace/colon/stop or
  // starts the string. The trailing \S keeps the ordinal's first content char.
  const marked = guarded.replace(/(?:^|(?<=[\s：:。；;，,]))(\d{1,2}[.、](?!\d)\s*\S)/gu, '\n$1');
  return marked.split(/[\r\n]/u)
    .map(c => c.trim().replace(/^\d{1,2}[.、](?!\d)\s*/u, '').trim())
    .map(c => c.replaceAll(THOUSANDS_GUARD, ','))
    .filter(c => c.length > 1 && !/^注[：:]?$/.test(c));
}

// Tag a single segment. Multiple tags are expected and preserved.
export function tagSegment(segment) {
  const tags = TAGS.filter(tag => tagRules[tag].test(segment));
  const cargos = CARGOS.filter(c => segment.includes(c));
  const restrictionMatch = tagRules.RESTRICTION.exec(segment);
  return {
    text: segment,
    tags,
    cargos,
    amounts: parseAmounts(segment),
    threshold: parseThreshold(segment),
    restriction: restrictionMatch ? restrictionMatch[0] : '',
  };
}

export function parseTransferRemarks(raw) {
  const cleaned = cleanTransferRemarks(raw);
  const segments = splitSegments(cleaned).map(tagSegment);
  const allTags = [...new Set(segments.flatMap(s => s.tags))];
  const allCargos = [...new Set(segments.flatMap(s => s.cargos))];
  return {
    raw: raw || '',
    cleaned,
    segments,
    tags: allTags,
    cargos: allCargos,
    amounts: segments.flatMap(s => s.amounts),
  };
}

// ---- L1: generic slot extraction ----
// Business vocabulary is kept in extensible pattern tables; the slot structure
// (scope / subject / polarity / action / amount / evidence / confidence) is
// grammatical and does not encode any specific remark. Adding a new cargo or
// fee word only extends a table, never L2/L3 logic.

// Extensible vocabulary: add entries here, not in rule evaluation.
export const SLOT_VOCAB = {
  cargo: CARGOS,
  deny: ['不收', '不接', '不承运', '不接受', '拒收', '禁运', '暂不收', '不可接', '不可收', '禁止'],
  only: ['仅收', '仅接', '只收', '只接', '仅限', '只限', '仅承运'],
  allow: ['可收', '可接', '能收', '能接', '接受', '承运', '可走'],
  surcharge: ['收取', '加收', '另收', '另计', '收费', '费用为', '加收', '加：', '加:'],
  notice: ['延误', '通知', '知悉', '注意', '告知', '请各位', '加强检查', '加强'],
  scope: ['中转', '转运', '卡转', '卡车', '卡车线路', '卡转点', '到达站', '仓库', '路径'],
};
const listPattern = words => words.length ? new RegExp(words.map(w => w.replace(/[.*+?^${}()|[\]\\]/gu, '\\$&')).join('|'), 'iu') : null;
const vocabPattern = {
  deny: listPattern(SLOT_VOCAB.deny),
  only: listPattern(SLOT_VOCAB.only),
  allow: listPattern(SLOT_VOCAB.allow),
  surcharge: listPattern(SLOT_VOCAB.surcharge),
  notice: listPattern(SLOT_VOCAB.notice),
  scope: listPattern(SLOT_VOCAB.scope),
  cargo: listPattern(SLOT_VOCAB.cargo),
};
const AIRPORT_CODE = /\b[A-Z]{3}\b/gu;
const CONDITION_HINT = /若|如果|如要|如从|除非|但\b|但是|须在|需在|超过|以上|以下/u;
const GENERIC_SUBJECT = /([\u4e00-\u9fff]{2,10}?)的货物/gu;
// An airport code after a destination cue is a destination dimension, not a
// transit. "目的地为加拿大(YYZ/YUL/YVR)" -> destinations; "经ORD卡转" -> transits.
const DESTINATION_CUE = /(?:目的地|目的港|到达|抵达|运至|去往|至)\s*(?:为|是)?\s*[（(\u4e00-\u9fff]*/u;

// Extracts seven slots from one segment. Scope captures where a rule applies
// (transit codes / warehouse names / thresholds); subject captures what it
// applies to; polarity + action derive the rule kind; confidence gates whether
// the rule may force a destructive decision (exclude) downstream.
export function extractSlots(segment) {
  const text = typeof segment === 'string' ? segment : segment?.text ?? '';
  if (!text) return null;
  const hits = {};
  for (const [key, pattern] of Object.entries(vocabPattern))
    hits[key] = pattern ? [...new Set(text.match(pattern) ?? [])] : [];

  const allCodes = [...new Set(text.match(AIRPORT_CODE) ?? [])];
  // A destination cue in front of the codes marks a destination dimension.
  // Otherwise they are transit codes. Cues naming a country/city without a
  // code still count as a destination dimension via the scope keyword below.
  const hasDestinationCue = DESTINATION_CUE.test(text);
  const destinations = hasDestinationCue ? allCodes : [];
  const transits = hasDestinationCue ? [] : allCodes;
  const warehouses = [...new Set(
    (text.match(/\b[A-Z][A-Za-z]{2,}\b/gu) ?? []).filter(w => !allCodes.includes(w)) )];
  const thresholds = [];
  for (const match of text.matchAll(thresholdPattern)) {
    const g = match.groups || {};
    if (g.side) thresholds.push({ value: Number(g.value), unit: g.unit.toUpperCase(), side: g.side, raw: match[0].trim() });
  }

  const subjects = [...new Set(hits.cargo)];
  for (const match of text.matchAll(GENERIC_SUBJECT)) {
    const candidate = match[1].trim();
    // A generic subject must not swallow surrounding polarity/scope words
    // (e.g. "卡转不收带电的货物" is not a cargo name).
    const noisy = [hits.deny, hits.only, hits.allow, hits.scope].some(list => list.some(w => candidate.includes(w)));
    if (!noisy && candidate.length >= 2 && !subjects.includes(candidate)) subjects.push(candidate);
  }

  const polarity = hits.deny.length ? 'deny'
    : hits.only.length ? 'only'
    : hits.allow.length ? 'allow'
    : CONDITION_HINT.test(text) ? 'conditional' : 'neutral';
  const amounts = parseAmounts(text).map(a => ({ ...a, feeName: feeNameNear(text, a.raw) }));
  // A priced amount with a billing unit (元/票, 元/文件, 元/公斤) is a fee even
  // without an explicit verb ("文件费422元/文件"). This is a generic signal,
  // independent of any particular fee noun.
  const pricedFee = amounts.some(a => a.per && /元|美元|美金|%/u.test(a.unit));
  const action = hits.deny.length || hits.only.length ? 'exclude'
    : hits.surcharge.length || pricedFee ? 'surcharge'
    : hits.notice.length ? 'notice' : 'none';
  const hasCondition = polarity !== 'neutral' || thresholds.length > 0;
  const high = hasCondition && subjects.length > 0
    && (action === 'exclude' || (action === 'surcharge' && amounts.length > 0));

  return {
    scope: { transits, destinations, warehouses, thresholds, keywords: hits.scope,
      destinationCue: hasDestinationCue },
    subject: subjects,
    polarity,
    action,
    amount: amounts,
    evidence: text,
    confidence: high ? 'high' : 'low',
  };
}

// Scene boundary: a clause that introduces a conditional frame (若/如果/但/须在…)
// or a concrete scope entity (airport code / named warehouse / route keyword)
// starts a NEW condition. Cargo subject must not propagate across this boundary —
// "红色卡转点Swissport…422元/文件" is a route condition, not a lithium surcharge.
// These are grammatical signals, not per-remark vocabulary.
const SCENE_KEYWORDS = new Set(['卡转点', '卡车线路', '仓库', '路径', '到达站', '中转', '转运', '卡转']);
function startsScene(slot) {
  if (CONDITION_HINT.test(slot.evidence)) return true;
  if (slot.scope.transits.length || slot.scope.destinations.length || slot.scope.warehouses.length) return true;
  if (slot.scope.destinationCue) return true;
  return slot.scope.keywords.some(k => SCENE_KEYWORDS.has(k));
}
// Human-readable label for a scope-conditioned fee, e.g. "Swissport卡转" or
// "目的地加拿大(YYZ/YUL/YVR)". A destination dimension is labelled by its cue
// plus named place/codes rather than being mistaken for a transit point.
export function sceneLabel(slot) {
  if (slot.scope.destinationCue || slot.scope.destinations.length) {
    const cue = slot.evidence.match(/(目的地|目的港|到达|抵达|运至|去往|至)\s*(为|是)?\s*([\u4e00-\u9fff]{2,12})/u);
    const place = cue ? cue[3] : '';
    const codes = slot.scope.destinations.join('/');
    return ['目的地', place, codes].filter(Boolean).join('');
  }
  const named = [...slot.scope.warehouses, ...slot.scope.transits];
  if (named.length) return named.join('·');
  const kw = slot.scope.keywords.filter(k => SCENE_KEYWORDS.has(k));
  return kw.length ? kw.join('·') : '';
}

// L1: numbered clauses are independent dimensions — resolve each one in
// isolation, then flatten. No subject/scene crosses a clause boundary. Inside
// ONE clause, commas are soft boundaries where a cargo subject or scene may
// propagate to a following action ("含锂电池的货物，收取610元/票").
function resolveClause(clauseText) {
  const segments = splitSegments(clauseText);
  const out = [];
  let carriedSubject = [];
  let sceneActive = false;
  let carriedSceneLabel = '';
  // Scene anchors (warehouse names / route keywords) must travel with the
  // scene so a following action clause ("要收取1.013元/公斤的费用") carries
  // the scope needed for the inquiry to verify whether it touched the scene.
  let carriedSceneScope = { warehouses: [], keywords: [] };
  for (const slot of segments.map(s => extractSlots(s)).filter(Boolean)) {
    if (slot.subject.length) {
      carriedSubject = slot.subject;
      sceneActive = false;
      carriedSceneLabel = '';
      carriedSceneScope = { warehouses: [], keywords: [] };
      slot.conditionType = 'cargo';
      slot.conditionLabel = '';
    } else if (startsScene(slot)) {
      sceneActive = true;
      slot.conditionType = 'scope';
      const label = sceneLabel(slot);
      if (label) carriedSceneLabel = label;
      slot.conditionLabel = label || carriedSceneLabel;
      carriedSceneScope = {
        warehouses: [...new Set([...carriedSceneScope.warehouses, ...slot.scope.warehouses])],
        keywords: [...new Set([...carriedSceneScope.keywords, ...slot.scope.keywords])],
      };
      if (slot.action === 'surcharge' && slot.amount.length) slot.confidence = 'high';
    } else if (sceneActive && (slot.action === 'surcharge' || slot.action === 'exclude')) {
      slot.conditionType = 'scope';
      slot.conditionLabel = sceneLabel(slot) || carriedSceneLabel;
      // Inherit scene anchors so this fee can be matched against the inquiry.
      slot.scope.warehouses = [...new Set([...slot.scope.warehouses, ...carriedSceneScope.warehouses])];
      slot.scope.keywords = [...new Set([...slot.scope.keywords, ...carriedSceneScope.keywords])];
      if (slot.amount.length) slot.confidence = 'high';
    } else if (carriedSubject.length) {
      slot.subject = [...carriedSubject];
      slot.inheritedSubject = true;
      slot.conditionType = 'cargo';
      slot.conditionLabel = '';
      const hasCondition = slot.polarity !== 'neutral' || slot.scope.thresholds.length > 0
        || slot.scope.transits.length > 0 || slot.scope.destinations.length
        || slot.scope.destinationCue || slot.scope.warehouses.length > 0;
      slot.confidence = (hasCondition || slot.action === 'surcharge' || slot.action === 'exclude')
        && slot.amount.length > 0 ? 'high' : slot.confidence;
    }
    out.push(slot);
  }
  return out;
}

export function extractSlotsFromRemarks(raw) {
  const cleaned = cleanTransferRemarks(raw);
  if (!cleaned) return { cleaned, slots: [] };
  const clauses = splitClauses(cleaned);
  // A note with no ordinal is a single dimension; keep the whole text together.
  const groups = (clauses.length ? clauses : [cleaned]).map(c => cleanTransferRemarks(c)).filter(Boolean);
  const slots = groups.flatMap(resolveClause);
  return { cleaned, slots };
}

// Three-dimension filter (categories + cargos + keywords), OR within a dimension,
// AND across dimensions. Never excludes on cargo applicability.
export function matchesTransferFilter(parsed, filter) {
  if (!filter) return true;
  const { categories = [], cargos = [], keywords = [] } = filter;
  if (!categories.length && !cargos.length && !keywords.length) return true;
  if (categories.length && !categories.some(c => parsed.tags.includes(c))) return false;
  if (cargos.length && !cargos.some(c => parsed.cargos.includes(c))) return false;
  if (keywords.length && !keywords.some(k => parsed.cleaned.includes(k))) return false;
  return true;
}

export const TRANSFER_TAGS = TAGS;
export const TRANSFER_CARGOS = CARGOS;

// ---- L2/L3: rule assembly and pure evaluation (moved from transferRules.mjs) ----


// Cargo priority: more specific tokens win when a phrase carries several
// (e.g. "含锂电池" -> 锂电, not the broader 电池). Extensible, not per-remark.
const CARGO_PRIORITY = ['电子烟', '危险品', '锂电', '温控', '冷藏', '带电',
  '电池', '液体', '粉末', '磁性', '普货'];

export function canonicalCargo(subjects) {
  const text = (subjects || []).join(' ');
  const found = CARGO_PRIORITY.filter(c => SLOT_VOCAB.cargo.includes(c) && text.includes(c));
  return found[0] || '';
}

// L2: turn slots into rules. A rule is data: scope / condition / action /
// surcharge / evidence / confidence. It never executes anything.
export function buildRules(raw) {
  const extracted = extractSlotsFromRemarks(raw);
  if (!extracted.cleaned) return { cleaned: '', rules: [] };
  const rules = [];
  for (const slot of extracted.slots) {
    if (slot.action === 'none' && slot.polarity === 'neutral') continue;
    const cargo = canonicalCargo(slot.subject);
    const scope = {
      transits: slot.scope.transits,
      destinations: slot.scope.destinations || [],
      destinationCue: Boolean(slot.scope.destinationCue),
      warehouses: slot.scope.warehouses,
      thresholds: slot.scope.thresholds,
      keywords: slot.scope.keywords,
    };
    const conditionType = slot.conditionType === 'scope' ? 'scope' : 'cargo';
    rules.push({
      scope,
      condition: { cargo, inherited: Boolean(slot.inheritedSubject), type: conditionType,
        label: slot.conditionLabel || '' },
      polarity: slot.polarity,
      action: slot.action,
      surcharge: slot.action === 'surcharge'
        ? slot.amount.map(a => ({ raw: a.raw, value: a.value, unit: a.unit, per: a.per,
          feeName: a.feeName || '' }))
        : [],
      evidence: slot.evidence,
      confidence: slot.confidence,
    });
  }
  return { cleaned: extracted.cleaned, rules };
}

function cargoMatches(rule, contextCargos) {
  const wanted = rule.condition.cargo;
  if (!wanted) return true;
  const cargos = contextCargos || [];
  if (cargos.includes(wanted)) return true;
  // A lithium rule also governs charged/battery cargo ("带电覆盖锂电"): the
  // broader cargo class must see a lithium-specific surcharge note. This is a
  // one-way widening — a lithium-only rule never makes a plain-cargo inquiry
  // match, and a charged-cargo rule never matches a lithium-only inquiry.
  if (wanted === '锂电' && cargos.some(c => c === '电池' || c === '带电')) return true;
  return false;
}

// Scope has two independent dimensions: transit codes (matched against the
// quote's intermediate stops) and destination codes (matched against this
// inquiry's destination). A rule with only a destination dimension must be
// tested against the destination, never against lineTransits — that mismatch
// is exactly why "目的地为加拿大(YYZ...)" failed on an SZX-ORD-YYZ quote.
function scopeMatches(rule, context) {
  const transits = (rule.scope.transits || []).map(x => x.toUpperCase());
  const destinations = (rule.scope.destinations || []).map(x => x.toUpperCase());
  if (!transits.length && !destinations.length) return true;

  if (destinations.length) {
    const dest = String(context.destination || '').toUpperCase();
    if (!dest) return true; // unknown destination: do not block
    if (!destinations.includes(dest)) return false;
  }
  if (transits.length) {
    const lineCodes = (context.transit || []).map(x => String(x).toUpperCase());
    if (!lineCodes.length) return true; // unknown line: do not block by scope
    if (!transits.some(code => lineCodes.includes(code))) return false;
  }
  return true;
}

// A scope-conditioned surcharge is DISPLAYED only when the inquiry can be
// shown to touch that scene. Evidence is verified by anchor type:
//   - destinations -> context.destination, transits -> context.transit
//     (both already verified above by scopeMatches; reaching here means hit)
//   - warehouses / route keywords (operational scenes with no airport code,
//     e.g. Swissport card transfer / warehouse) -> inquiry verbatim content
// A scene with no verifiable anchor cannot be proven by the inquiry => omit.
// This is display gating only; it never changes exclusion or pricing.
function scopeFeeVisible(rule, context) {
  const scope = rule.scope || {};
  if ((scope.destinations || []).length || (scope.transits || []).length) return true;
  const anchors = [...(scope.warehouses || []), ...(scope.keywords || [])]
    .filter(Boolean).map(x => String(x));
  if (!anchors.length) return false;
  const content = String(context.content || '');
  if (!content) return false;
  const norm = s => s.normalize('NFKC').toLocaleLowerCase();
  const text = norm(content);
  return anchors.some(a => text.includes(norm(a)));
}

// L3: pure evaluate. Never mutates rule/context, never throws on missing data.
// Returns exactly { exclude, surcharge, explain, confidence }.
// Only high-confidence rules can force exclude or claim a surcharge amount.
// evaluate() stays pure. Surcharges are returned as structured items carrying
// their condition type/label so L4 can render cargo fees and route/warehouse
// fees with the right, distinct labels. The flat `surcharge` string list is
// kept for backwards compatibility with existing callers/tests.
export function evaluate(rule, context = {}) {
  const result = { exclude: false, surcharge: [], surchargeItems: [], explain: [], confidence: rule?.confidence };
  if (!rule || rule.confidence !== 'high') return result;
  // Cargo gating applies to every rule that has a cargo subject, and to all
  // exclusion rules (a "不收X" ban is always cargo-specific). Only route/
  // warehouse-conditioned SURCHARGES bypass the cargo gate — they apply to the
  // line itself and must not be dropped for 普货/带电 inquiries.
  const isScopeFee = rule.condition.type === 'scope' && rule.action === 'surcharge';
  if (!isScopeFee && !cargoMatches(rule, context.cargos)) return result;
  if (!scopeMatches(rule, context)) return result;

  if (rule.action === 'exclude' && (rule.polarity === 'deny' || rule.polarity === 'only')) {
    result.exclude = true;
    result.explain.push(rule.evidence);
  } else if (rule.action === 'surcharge' && rule.surcharge.length) {
    // Scope fees need inquiry-side evidence that the scene was touched;
    // cargo fees keep their existing cargo gate and are unaffected.
    if (isScopeFee && !scopeFeeVisible(rule, context)) return result;
    result.surcharge = rule.surcharge.map(s => s.raw);
    result.surchargeItems = rule.surcharge.map(s => ({
      raw: s.raw,
      feeName: s.feeName || '',
      type: rule.condition.type,
      label: rule.condition.label || '',
      cargo: rule.condition.cargo || '',
    }));
    result.explain.push(rule.evidence);
  }
  return result;
}

export function evaluateAll(raw, context = {}) {
  const built = buildRules(raw);
  const outcomes = built.rules.map(rule => evaluate(rule, context));
  const seenItem = new Set();
  const surchargeItems = outcomes.flatMap(o => o.surchargeItems).filter(item => {
    const key = `${item.type}|${item.label}|${item.raw}`;
    if (seenItem.has(key)) return false;
    seenItem.add(key);
    return true;
  });
  return {
    cleaned: built.cleaned,
    exclude: outcomes.some(o => o.exclude),
    surcharge: [...new Set(outcomes.flatMap(o => o.surcharge))],
    surchargeItems,
    explain: [...new Set(outcomes.flatMap(o => o.explain))],
  };
}
