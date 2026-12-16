// Backward-compatible facade. Generic L0-L1 implementation now lives in
// remarkRules.mjs so price remarks and transfer remarks share one kernel.
// Existing import paths stay unchanged.
export {
  parseAmounts, feeNameNear, parseThreshold, cleanTransferRemarks,
  splitSegments, splitClauses, tagSegment, parseTransferRemarks,
  SLOT_VOCAB, extractSlots, sceneLabel, extractSlotsFromRemarks,
  matchesTransferFilter, TRANSFER_TAGS, TRANSFER_CARGOS,
} from './remarkRules.mjs';
