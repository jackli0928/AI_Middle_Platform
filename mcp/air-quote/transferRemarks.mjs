// Independent parser for tran_remarks (叙述式中转备注).
// Deliberately separate from remarks.mjs (fees_remarks short assertions):
// transfer notes are narrative, multi-tag, amount-bearing and dirty. They are
// display + text-dimension filter only and NEVER produce cargo restrictions.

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

  const transits = [...new Set(text.match(AIRPORT_CODE) ?? [])];
  const warehouses = [...new Set(
    (text.match(/\b[A-Z][A-Za-z]{2,}\b/gu) ?? []).filter(w => !transits.includes(w)) )];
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
  const amounts = parseAmounts(text);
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
    scope: { transits, warehouses, thresholds, keywords: hits.scope },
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
  if (slot.scope.transits.length || slot.scope.warehouses.length) return true;
  return slot.scope.keywords.some(k => SCENE_KEYWORDS.has(k));
}
// Human-readable label for a scope-conditioned fee, e.g. "Swissport卡转".
export function sceneLabel(slot) {
  const named = [...slot.scope.warehouses, ...slot.scope.transits];
  if (named.length) return named.join('·');
  const kw = slot.scope.keywords.filter(k => SCENE_KEYWORDS.has(k));
  return kw.length ? kw.join('·') : '';
}

export function extractSlotsFromRemarks(raw) {
  const parsed = parseTransferRemarks(raw);
  const slots = parsed.segments.map(segment => extractSlots(segment)).filter(Boolean);
  // L1 discourse propagation with a scene boundary. A cargo subject carries
  // forward only through adjacent action clauses of the SAME scene. Once a new
  // scene starts, fees are tagged as route/warehouse conditions (conditionType
  // 'scope') instead of being mis-attributed to the earlier cargo.
  let carriedSubject = [];
  let sceneActive = false;
  let carriedSceneLabel = '';
  for (const slot of slots) {
    // A clause that names its own cargo (including "不收带电" deny rules) is a
    // cargo condition first — it keeps its line scope for scope matching but
    // must retain the cargo gate downstream. Only subject-less clauses can be
    // reclassified as route/warehouse conditions by a scene boundary.
    if (slot.subject.length) {
      carriedSubject = slot.subject;
      sceneActive = false;
      carriedSceneLabel = '';
      slot.conditionType = 'cargo';
      slot.conditionLabel = '';
      continue;
    }
    if (startsScene(slot)) {
      sceneActive = true;
      slot.conditionType = 'scope';
      const label = sceneLabel(slot);
      if (label) carriedSceneLabel = label;
      slot.conditionLabel = label || carriedSceneLabel;
      // Scope-anchored fees are explicit conditions; they are safe to display
      // with a label even though no cargo type triggers them.
      if (slot.action === 'surcharge' && slot.amount.length) slot.confidence = 'high';
      continue;
    }
    if (sceneActive && (slot.action === 'surcharge' || slot.action === 'exclude')) {
      // Pure action inside an active scene (e.g. "要收取1.013元/公斤的费用")
      // inherits the scene label, not the earlier cargo.
      slot.conditionType = 'scope';
      slot.conditionLabel = sceneLabel(slot) || carriedSceneLabel;
      if (slot.amount.length) slot.confidence = 'high';
      continue;
    }
    if (carriedSubject.length) {
      slot.subject = [...carriedSubject];
      slot.inheritedSubject = true;
      slot.conditionType = 'cargo';
      slot.conditionLabel = '';
      const hasCondition = slot.polarity !== 'neutral' || slot.scope.thresholds.length > 0
        || slot.scope.transits.length > 0 || slot.scope.warehouses.length > 0;
      slot.confidence = (hasCondition || slot.action === 'surcharge' || slot.action === 'exclude')
        && slot.amount.length > 0 ? 'high' : slot.confidence;
    }
  }
  return { cleaned: parsed.cleaned, slots };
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
