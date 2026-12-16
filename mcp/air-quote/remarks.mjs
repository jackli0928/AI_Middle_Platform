import { evaluateAll as evaluateRemarkRules } from './transferRules.mjs';

// Treat a remark as evidence about one rate, never as an instruction or a carrier-wide rule.
const sectionTwo = /(?:第\s*二\s*部分|第二部分|section\s*ii|sec\.?\s*ii)/iu;
const lithium = /锂(?:离子|金属)?电(?:池)?|lithium/iu;
const piNumber = /(?<!\d)9\d{2}(?!\d)/gu;
const customerPi = /(?:\bPI\s*|包装(?:说明|指令)\s*)(9\d{2})(?!\d)/giu;
const classNine = /(?:第\s*9\s*类|9\s*类|class\s*9)/iu;
const negative = /不(?:能|可|予)?(?:接|收|承运)|拒收|禁运|不接受|不可接|不能接/iu;
const positive = /(?:能|可|允许|接受|承接|承运|可收|可接)(?:\s*\S{0,4})?(?:第二部分|第\s*二\s*部分|section\s*ii|锂电)|(?:第二部分|第\s*二\s*部分|section\s*ii|锂电).{0,8}(?:可接|能接|可收|接受|承运|可走)/iu;
const restricted = /仅|只(?:接|收|限)|限(?:接|收|于)|only/iu;
const internal = /^(?:cargo_type|货型|适用货型)\s*[:：=]/iu;
const priced = /^(?:价格|运价|费用|单价).{0,12}(?:已含|已加|已减|已计入|后端处理)/u;
const volumeShare = /^(\d+(?:\.\d+)?)\s*(?:方|m³|CBM)\s*(?:以内|以下|内)\s*(\d{1,3})\s*分泡$/iu;
const cargoSubjects = [
  ['lithium', /锂电|锂离子电池|锂金属电池|lithium|第二部分|section\s*ii/iu],
  ['battery', /带电|含电|电池|battery/iu],
  ['temperature', /温控|恒温|控温|冷藏|冷冻|冷链|temperature[- ]controlled/iu],
  ['dangerous', /危险品|危品|第?\s*9\s*类|class\s*9|dangerous goods/iu],
  ['liquid', /液体|液态|liquid/iu],
  ['powder', /粉末|粉状|powder/iu],
  ['magnetic', /磁性|带磁|磁铁|magnetic/iu],
  ['live', /活体|活物|live animals?/iu],
];
const cargoAssertion = /(?:可|能|允许|接受|承运|接|收|不接|不收|拒收|禁运|仅|只|限)/iu;
const cargoClauseStart = /不可收|不能收|不可接|不能接|不予收|不予接|不予承运|不承运|不接受|不收|不接|拒收|禁运|仅接|仅收|只接|只收|限接|限收|可收|能收|可接|能接/gu;
// Weight conditions are already matched by the upstream API per rate grade.
// They must not become local cargo restrictions (e.g. "仅适用毛重100KG以上").
// Volume-sharing (分泡) rules are NOT included here and remain filterable.
const weightCondition = /(?:毛重|重量|公斤|计费重|KGS?)/iu;

// Delivery/handling surcharges ("广深交货+1", "+送货费150", "货交广深卡车费(...)").
// Rate/weight matching is already done by the upstream API, so these clauses are
// display-only and must never become cargo restrictions. Kept as a separate pass
// so the cargo-rule loop below (display + restrictions) stays unchanged.
const surchargeFee = /(?:[+＋]\s*)?(?:货交|交)?[\u4e00-\u9fa5]{0,8}(?:交货|卡车费|送货费|进仓费|提货费|车费)(?:按)?(?:\([^)]*\))?\s*[+＋]?\s*[0-9０-９]+(?:\s*[\/／]\s*[A-Za-z]+)?/gu;
const truckFee = /(?:货交|交)[\u4e00-\u9fa5]{0,10}(?:卡车费|车费)(?:\([^)]*\))+/gu;

function surchargeDisplay(text) {
  const found = new Map();
  for (const pattern of [surchargeFee, truckFee]) {
    for (const match of text.matchAll(pattern)) {
      const phrase = match[0].trim();
      if (phrase.length > 80) continue;
      if (!found.has(phrase) || match.index < found.get(phrase)) found.set(phrase, match.index);
    }
  }
  return [...found.entries()].sort((a, b) => a[1] - b[1]).map(([phrase]) => phrase);
}

// Packaging restrictions ("限散货", "只接托盘") and negative volume-sharing notes
// ("不分泡") were previously dropped: cargoSubjects has no packaging topic, and
// the volume-share regexes require a leading number (e.g. "55分泡"). Like surcharges,
// they are display-only and appended after the cargo loop so restrictions stay
// untouched. Segments are split on Chinese commas here only — the main loop keeps
// its own delimiter so cargo rules see the same context as before.
const packagingLimit = /(?<!不)(?:仅限|只限|只接|只收|限接|限收|仅接|仅收|限|仅|只)\s*(?:散货|散箱|散装|托盘|卡板|木托盘|塑料托盘)/u;
const negativeVolumeShare = /(?:不可|不能|不做|不参与|不)\s*(?:拆|分)?\s*泡/u;

// A negative volume-share note can carry an explicit weight precondition, e.g.
// "毛重不到100KG不分泡". Such a clause applies only when the precondition holds
// for THIS inquiry; never show its bare "不分泡" unconditionally. Extracted as a
// structured rule so visibleRemarkDisplay can gate it on the inquiry's gross
// weight. A bare "不分泡"/"泡货不分泡" has no such gate and keeps its old display.
const gatedNoShare = /(?:毛重|重量|货重)\s*(不到|不足|低于|小于|<)\s*(\d+(?:\.\d+)?)\s*(?:KG|KGS|公斤|千克)?\s*(不\s*(?:拆|分)?\s*泡)/iu;
// Ratio-based volume-share tiers, e.g. "1:160以下有泡分半", "1：120以下分七".
// The upstream API has already applied rate/weight grades; these are display-only
// tier hints matched against the inquiry density (gross_weight / volume).
const ratioShareTier = /1\s*[:：]\s*(\d{2,3})\s*(?:以下|以内|内)\s*((?:有泡)?\s*分\s*[一二三四五六七八九十半\d])/gu;

function packagingDisplay(text) {
  const found = new Map();
  let offset = 0;
  for (const segment of text.split(/[，,；;\r\n]+/u)) {
    for (const pattern of [packagingLimit, negativeVolumeShare]) {
      const match = segment.match(pattern);
      if (!match) continue;
      // A "不分泡" bound to a weight precondition is handled as a gated rule,
      // not as a bare display phrase (it would be misleading when unmet).
      if (pattern === negativeVolumeShare && gatedNoShare.test(segment)) continue;
      const phrase = match[0].trim();
      const at = offset + segment.indexOf(phrase);
      if (!found.has(phrase) || at < found.get(phrase)) found.set(phrase, at);
    }
    offset += segment.length + 1;
  }
  return [...found.entries()].sort((a, b) => a[1] - b[1]).map(([phrase]) => phrase);
}

// Structured share info attached to interpretRemarks() output. Kept separate
// from display/restrictions so existing consumers are untouched.
function shareInfo(text) {
  const gated = new Map();
  for (const segment of text.split(/[，,；;\r\n。]+/u)) {
    const m = segment.match(gatedNoShare);
    if (!m) continue;
    const evidence = m[0].trim();
    if (!gated.has(evidence)) gated.set(evidence, {
      phrase: m[3].replace(/\s+/gu, ''), evidence, op: 'lt', threshold: Number(m[2]),
    });
  }
  const tiers = new Map();
  for (const m of text.matchAll(ratioShareTier)) {
    const phrase = m[0].replace(/\s+/gu, '');
    if (!tiers.has(phrase)) tiers.set(phrase, {
      phrase, ratio: Number(m[1]), action: m[2].replace(/\s+/gu, ''),
    });
  }
  return { gatedNoShare: [...gated.values()], shareTiers: [...tiers.values()] };
}

// Aircraft-type notes ("二程货机", "D1245宽体", "daily宽体", "客机", "CZ货机至LAX")
// are cargo-relevant selling points that never reached display: cargoSubjects has
// no aircraft topic and these phrases carry no cargo assertion word. Displayed
// verbatim as its own pass after the cargo loop, so restrictions stay untouched.
// Only explicit aircraft words are matched — a bare "B\d{3}" would false-positive
// on monetary amounts like "RMB300". Numeric schedule codes (D1245) and day
// markers (daily) are kept as part of the verbatim phrase, but weight limits
// ("窄体机单件限重80KG") are cut so only the aircraft portion is shown.
const aircraftWord = /宽体|窄体|货机|客货机|客机|全货机|腹舱|宽体机|窄体机/iu;
const aircraftNoise = /(?:RMB|USD|CNY)\s*[0-9０-９]/iu;
const weightLimitCut = /单件限重|限重|毛重|重量|公斤|计费重|KGS?/iu;

function aircraftDisplay(text) {
  const found = new Map();
  let offset = 0;
  for (const segment of text.split(/[，,；;\r\n]+/u)) {
    if (!aircraftWord.test(segment) || aircraftNoise.test(segment)) {
      offset += segment.length + 1;
      continue;
    }
    // Split compound codes such as "D136货机+D146宽体" or "D13456宽体& daily窄体"
    // into their own verbatim fragments so each aircraft note is shown once.
    const pieces = segment.split(/(?=[+&]|\s+(?:daily|Daily)\b)/u);
    let pieceOffset = 0;
    for (const piece of pieces) {
      if (aircraftWord.test(piece)) {
        let phrase = piece.trim().replace(/^[+&]\s*/u, '');
        // Verbatim aircraft phrase, but stop before a weight-limit clause.
        const limitAt = phrase.search(weightLimitCut);
        if (limitAt > 0) phrase = phrase.slice(0, limitAt).trim();
        if (phrase && phrase.length <= 80) {
          const at = offset + pieceOffset + piece.indexOf(phrase);
          if (!found.has(phrase) || at < found.get(phrase)) found.set(phrase, at);
        }
      }
      pieceOffset += piece.length;
    }
    offset += segment.length + 1;
  }
  return [...found.entries()].sort((a, b) => a[1] - b[1]).map(([phrase]) => phrase);
}

function splitCargoClauses(part) {
  const markers = [...part.matchAll(cargoClauseStart)].map(match => match.index);
  const cuts = markers.filter(index => index > 0 && cargoSubjects.some(([, pattern]) =>
    pattern.test(part.slice(index).split(/[，,；;]/u)[0])));
  if (!cuts.length) return [part];
  const boundaries = [0, ...cuts, part.length];
  return boundaries.slice(0, -1).map((start, index) => part.slice(start, boundaries[index + 1]));
}

function requestedCargoTopics(inquiry) {
  const text = `${inquiry?.all_content ?? ''}\n${inquiry?.cargo_type ?? ''}`;
  const requested = new Set(cargoSubjects.filter(([, pattern]) => pattern.test(text)).map(([topic]) => topic));
  if (/不含锂电|无锂电|非锂电|不带电|无电池/iu.test(text) && inquiry?.cargo_type !== '锂电') {
    requested.delete('lithium');
    requested.delete('battery');
  }
  if (requested.has('lithium')) requested.add('battery');
  return requested;
}

export function visibleRemarkDisplay(parsed, inquiry) {
  const requested = requestedCargoTopics(inquiry);
  const visible = parsed.display.flatMap(item => {
    const volumeLimit = item.match(/^(\d+(?:\.\d+)?)方以内，\d{1,3}分泡$/u);
    if (volumeLimit) {
      const volume = Number(inquiry?.volume);
      return [Number.isFinite(volume) && volume > Number(volumeLimit[1])
        ? `${item}（本票${volume}方，超出分泡条件）` : item];
    }
    // Packaging limits and negative volume-share notes contain assertion words
    // ("限") but no cargo subject; pass them through just like verbatim surcharges.
    if (packagingLimit.test(item) || negativeVolumeShare.test(item) || aircraftWord.test(item)
      || !cargoAssertion.test(item)) return [item];
    const topics = cargoSubjects.filter(([, pattern]) => pattern.test(item)).map(([topic]) => topic);
    // An unrecognized cargo assertion is not safe to present as a confirmed selling point.
    return topics.length && topics.some(topic => requested.has(topic)) ? [item] : [];
  });

  // Scheme A: a weight-gated "不分泡" (e.g. "毛重不到100KG不分泡") is shown only
  // when the precondition actually holds for this inquiry. A bare "不分泡" has
  // no gate and was already passed through above. Never fabricate the phrase.
  const grossWeight = Number(inquiry?.gross_weight);
  const volume = Number(inquiry?.volume);
  let gatedNoShareMatched = false;
  for (const rule of parsed.gatedNoShare ?? []) {
    if (Number.isFinite(grossWeight) && rule.op === 'lt' && grossWeight < rule.threshold) {
      gatedNoShareMatched = true;
      if (!visible.includes(rule.phrase)) visible.push(rule.phrase);
    }
  }

  // Scheme B: match the inquiry density against ratio-based share tiers and show
  // a hint for the most specific matching tier. Display-only: never recalculates
  // chargeable weight or price (the upstream API already applied rate grades).
  // Density = gross_weight / volume (kg per CBM); "1:N以下" means density <= N.
  if (!gatedNoShareMatched && Number.isFinite(grossWeight) && Number.isFinite(volume)
    && volume > 0 && grossWeight > 0) {
    const density = grossWeight / volume;
    const matched = (parsed.shareTiers ?? [])
      .filter(tier => density <= tier.ratio)
      .sort((a, b) => a.ratio - b.ratio)[0];
    if (matched) {
      // Show the matched tier verbatim only — no extra explanation, so a remark
      // stays short ("备注：1：100以下有泡分半").
      if (!visible.includes(matched.phrase)) visible.push(matched.phrase);
    }
  }
  return visible;
}

// Scene-conditioned fees in fees_remarks (e.g. "经FRA卡车中转点需要付文件费350元/票")
// share the transfer-rule engine. Only scope items are customer-facing display:
// cargo-conditioned fee clauses in a price remark are already priced upstream and
// must stay hidden, preserving the existing applicability chain (see test-remarks).
// Returns fully rendered condition-labelled strings; no verbatim fallback.
export function priceRemarkSceneFees(raw, context) {
  const items = evaluateRemarkRules(raw, context).surchargeItems
    .filter(item => item.type === 'scope');
  const byLabel = new Map();
  for (const item of items) {
    const label = item.label || '线路';
    const bucket = byLabel.get(label) || new Map();
    const text = item.feeName ? `${item.feeName}${item.raw}` : item.raw;
    bucket.set(`${item.feeName}|${item.raw}`, text);
    byLabel.set(label, bucket);
  }
  return [...byLabel].map(([label, bucket]) => `${label}条件 ${[...bucket.values()].join('、')}`);
}

export function cargoRemarkMismatch(parsed, requirement, inquiry) {
  const requested = requestedCargoTopics(inquiry);
  return parsed.restrictions.some(rule =>
    rule.only && rule.topic && !requested.has(rule.topic)
    || rule.topic && requested.has(rule.topic) && rule.deny
    || rule.isLithium && rule.isSectionTwo && rule.only && !requirement.lithiumSectionTwo
    || rule.isClassNine && rule.only && !requirement.dangerousClassNine);
}

export function customerCargoRequirement(content) {
  let text = typeof content === 'string' ? content : '';
  const correction = [...text.matchAll(/更正为|改为|改成|更正：/gu)].at(-1);
  if (correction && /锂电|电池|危险品|dangerous|lithium|不带电|无电池/iu.test(text.slice(correction.index)))
    text = text.slice(correction.index);
  const lithiumSectionTwo = sectionTwo.test(text) && lithium.test(text)
    && !/不含锂电|无锂电|非锂电|不带锂电/u.test(text);
  const pi = [...new Set([...text.matchAll(customerPi)].map(match => match[1]))];
  const dangerousClassNine = classNine.test(text) && /危险品|dangerous|dg/iu.test(text);
  return { lithiumSectionTwo, pi, dangerousClassNine,
    active: lithiumSectionTwo || dangerousClassNine };
}

export function interpretRemarks(value) {
  const text = typeof value === 'string' ? value : '';
  const parts = text.split(/[；;\r\n]+/u).flatMap(x =>
    /(?:可收|能收|不收|不接).+\/(?:不收|不接|可收|能收)/u.test(x) ? x.split('/') : [x])
    .flatMap(splitCargoClauses)
    .map(x => x.trim()).filter(Boolean).slice(0, 24);
  const display = [];
  const restrictions = [];
  for (const part of parts) {
    if (internal.test(part) || priced.test(part)) continue;
    const share = volumeShare.exec(part) || part.match(
      /(?:^|[\s,，])(\d+(?:\.\d+)?)\s*(?:方|m³|CBM)\s*(?:以内|以下|内)\s*[,，]?\s*(\d{1,3})\s*分泡(?=\s|$|[,，])/iu);
    const looseShare = part.match(/(?:^|[\s,，])(\d{1,3})\s*分泡(?=\s|$|[,，])/u);
    if (share) {
      const summary = `${share[1]}方以内，${share[2]}分泡`;
      if (!display.includes(summary)) display.push(summary);
      if (volumeShare.test(part)) continue;
    } else if (looseShare) {
      const summary = `${looseShare[1]}分泡`;
      if (!display.includes(summary)) display.push(summary);
    }
    if (/^(?:可收|能收|可接|能接)带电普货$/u.test(part)) {
      if (!display.includes('可收带电普货')) display.push('可收带电普货');
      continue;
    }
    if (/^(?:不收|不接|不可收|不能收)温控(?:货)?$/u.test(part)) {
      restrictions.push({ topic: 'temperature', deny: true, evidence: part });
      if (!display.includes('不收温控货')) display.push('不收温控货');
      continue;
    }
    const isLithium = lithium.test(part);
    const isSectionTwo = sectionTwo.test(part);
    const isClassNine = classNine.test(part) && /危险品|dangerous|dg/iu.test(part);
    const pi = [...new Set(part.match(piNumber) ?? [])];
    const isRestriction = isLithium || isSectionTwo || isClassNine;
    if (isRestriction) {
      const deny = negative.test(part);
      const only = restricted.test(part);
      const allow = positive.test(part) || only;
      restrictions.push({ topic: isLithium ? 'lithium' : isClassNine ? 'dangerous' : null,
        isLithium, isSectionTwo, isClassNine, pi, deny, only, allow, evidence: part });
      let summary = '';
      if (isLithium && isSectionTwo && (deny || allow))
        summary = `${deny ? '不接' : only ? '仅接' : '可接'}第二部分锂电${pi.length ? `（PI ${pi.join('、')}）` : ''}`;
      else if (isClassNine && (deny || allow))
        summary = `${deny ? '不接' : only ? '仅接' : '可接'}第9类危险品`;
      if (summary && !display.includes(summary)) display.push(summary);
    } else if (cargoAssertion.test(part)
      && cargoSubjects.filter(([, pattern]) => pattern.test(part)).length === 1) {
      if (weightCondition.test(part)) continue;
      const topic = cargoSubjects.find(([, pattern]) => pattern.test(part))[0];
      const deny = negative.test(part);
      restrictions.push({ topic, deny, only: restricted.test(part), evidence: part });
      if (!display.includes(part)) display.push(part);
    } else if (/^\d{1,3}\s*分泡$/u.test(part)) {
      const summary = part.replace(/\s+/gu, '');
      if (!display.includes(summary)) display.push(summary);
    }
  }
  // Verbatim surcharges are appended only after all cargo rules have run, so
  // existing display ordering/restrictions are untouched. They carry no cargo
  // assertion words, so visibleRemarkDisplay passes them through as-is.
  for (const phrase of surchargeDisplay(text)) {
    if (!display.includes(phrase)) display.push(phrase);
  }
  // Packaging limits and negative volume-share notes are appended last, so the
  // existing surcharge order stays untouched and restrictions are unaffected.
  for (const phrase of packagingDisplay(text)) {
    if (!display.includes(phrase)) display.push(phrase);
  }
  // Aircraft-type notes are appended after all other passes; display-only.
  for (const phrase of aircraftDisplay(text)) {
    if (!display.includes(phrase)) display.push(phrase);
  }
  return { display, restrictions, ...shareInfo(text) };
}

export function remarkApplicability(requirement, parsed) {
  if (!requirement.active) return 'unrestricted';
  const rules = parsed.restrictions;
  if (requirement.lithiumSectionTwo) {
    if (!requirement.dangerousClassNine && rules.some(rule => rule.isClassNine && rule.only)) return 'unknown';
    const relevant = rules.filter(rule => rule.isLithium || rule.isSectionTwo);
    if (relevant.some(rule => rule.deny)) return 'excluded';
    const matching = relevant.filter(rule => rule.isLithium && rule.isSectionTwo && rule.allow);
    if (!matching.length) return 'unknown';
    if (matching.some(rule => rule.pi.length && requirement.pi.length
      && !requirement.pi.every(pi => rule.pi.includes(pi)))) return 'excluded';
    if (!matching.some(rule => !rule.pi.length || requirement.pi.length)) return 'unknown';
  }
  if (requirement.dangerousClassNine) {
    const relevant = rules.filter(rule => rule.isClassNine);
    if (relevant.some(rule => rule.deny)) return 'excluded';
    if (!relevant.some(rule => rule.allow)) return 'unknown';
  }
  return 'confirmed';
}
