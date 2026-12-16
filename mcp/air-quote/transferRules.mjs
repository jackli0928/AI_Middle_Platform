// Backward-compatible facade. Generic L2-L3 implementation now lives in
// remarkRules.mjs so price remarks and transfer remarks share one kernel.
// Existing import paths stay unchanged.
export { canonicalCargo, buildRules, evaluate, evaluateAll } from './remarkRules.mjs';
