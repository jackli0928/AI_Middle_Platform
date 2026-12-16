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

export function splitSegments(cleaned) {
  if (!cleaned) return [];
  return cleaned
    .normalize('NFKC')
    .split(/[\r\n。；;]|(?<=\S)(?=\d{1,2}[.、](?!\d)\s*\S)/u)
    .map(s => s.trim().replace(/^\d{1,2}[.、](?!\d)\s*/u, '').trim())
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
