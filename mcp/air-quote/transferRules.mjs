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
      warehouses: slot.scope.warehouses,
      thresholds: slot.scope.thresholds,
      keywords: slot.scope.keywords,
    };
    rules.push({
      scope,
      condition: { cargo, inherited: Boolean(slot.inheritedSubject) },
      polarity: slot.polarity,
      action: slot.action,
      surcharge: slot.action === 'surcharge'
        ? slot.amount.map(a => ({ raw: a.raw, value: a.value, unit: a.unit, per: a.per }))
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

function scopeMatches(rule, context) {
  const transits = (rule.scope.transits || []).map(x => x.toUpperCase());
  if (!transits.length) return true;
  const lineCodes = (context.transit || []).map(x => String(x).toUpperCase());
  if (!lineCodes.length) return true; // unknown line: do not block by scope
  return transits.some(code => lineCodes.includes(code));
}

// L3: pure evaluate. Never mutates rule/context, never throws on missing data.
// Returns exactly { exclude, surcharge, explain, confidence }.
// Only high-confidence rules can force exclude or claim a surcharge amount.
export function evaluate(rule, context = {}) {
  const result = { exclude: false, surcharge: [], explain: [], confidence: rule?.confidence };
  if (!rule || rule.confidence !== 'high') return result;
  if (!cargoMatches(rule, context.cargos)) return result;
  if (!scopeMatches(rule, context)) return result;

  if (rule.action === 'exclude' && (rule.polarity === 'deny' || rule.polarity === 'only')) {
    result.exclude = true;
    result.explain.push(rule.evidence);
  } else if (rule.action === 'surcharge' && rule.surcharge.length) {
    result.surcharge = rule.surcharge.map(s => s.raw);
    result.explain.push(rule.evidence);
  }
  return result;
}

export function evaluateAll(raw, context = {}) {
  const built = buildRules(raw);
  const outcomes = built.rules.map(rule => evaluate(rule, context));
  return {
    cleaned: built.cleaned,
    exclude: outcomes.some(o => o.exclude),
    surcharge: [...new Set(outcomes.flatMap(o => o.surcharge))],
    explain: [...new Set(outcomes.flatMap(o => o.explain))],
  };
}
