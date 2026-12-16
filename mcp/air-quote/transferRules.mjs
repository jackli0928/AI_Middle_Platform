// Narrative-to-Rule, L2 (rule assembly) + L3 (pure evaluation).
// Reads only generic slots from transferRemarks.mjs. No fees_remarks coupling,
// no per-remark constants. Vocabulary lives in SLOT_VOCAB (L1); this file only
// knows slot structure and how a scope/condition/action is evaluated.

import { extractSlotsFromRemarks, SLOT_VOCAB } from './transferRemarks.mjs';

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
