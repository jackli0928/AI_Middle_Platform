#!/usr/bin/env node
import { createInterface } from 'node:readline';
import { readFileSync } from 'node:fs';
import { customerCargoRequirement, interpretRemarks, remarkApplicability,
  visibleRemarkDisplay, cargoRemarkMismatch, priceRemarkSceneFees } from './remarks.mjs';
import { parseTransferRemarks, matchesTransferFilter, TRANSFER_TAGS, TRANSFER_CARGOS } from './transferRemarks.mjs';
import { evaluateAll as evaluateTransferRules } from './transferRules.mjs';

const endpoint = 'https://new.keytong.com/priceListAPI/findPriceInfors';
const noQuotes = { status: 'no_quotes', customerReply: '运价系统未匹配到运价，请咨询航线获取价格，谢谢！', quotes: [] };
const packingAliases = new Map([
  ['托盘', ['PLT', 'PLTS', 'pallet', 'pallets', '托', '托盘', '木托盘', '塑料托盘']],
  ['卡板', ['卡板']],
  ['超高托盘', ['超高托盘']],
  ['桶', ['drum', 'drums', 'barrel', 'barrels', '桶', '桶装']],
  ['卷', ['roll', 'rolls', '卷', '卷装']],
  ['袋', ['bag', 'bags', 'sack', 'sacks', '袋', '袋装']],
  ['纸箱', ['carton', 'cartons', 'CTN', 'CTNS', '纸箱']],
  ['木箱', ['wooden case', 'wooden cases', 'wooden crate', 'wooden crates', '木箱']],
  ['框箱', ['crate', 'crates', '框箱']],
  ['捆包', ['bale', 'bales', '捆', '捆包']],
  ['散货', ['散货']],
]);
const packingByAlias = new Map(Array.from(packingAliases, ([packing, aliases]) =>
  aliases.map(alias => [alias.toLowerCase(), packing])).flat());
const packingPattern = Array.from(packingByAlias.keys()).sort((a, b) => b.length - a.length)
  .join('|');
const properties = {
  origin: { type: 'string', description: '起运地，机场代码优先' },
  destination: { type: 'string', description: '目的地，机场代码优先' },
  piece: { type: 'integer', minimum: 1, maximum: 2147483647 },
  gross_weight: { type: 'number', exclusiveMinimum: 0, description: '总毛重 kg' },
  volume: { type: 'number', exclusiveMinimum: 0, description: '总体积 m³。可使用客户明确提供的总量，或按尺寸和各组件数计算。尺寸未注明单位时按厘米换算；尺寸或件数不足时先补齐。' },
  cargo_type: { enum: ['普货', '带电', '锂电', '温控', '电商', '冷藏', '危险品'], description: '已确认的货物类别；锂电与普通带电分开，包装或品名不能单独确定货型' },
  cargo_filter: { type: 'object', description: '仅用于本地逐条备注筛选，不发送到上游 API。lithiumSection 为已确认的锂电 Section，pi 为已确认的包装指令编号。',
    properties: { lithiumSection: { enum: ['II'] }, pi: { type: 'string' } }, additionalProperties: false },
  base_rate_only: { type: 'boolean', description: '客户明确同意仅查基础参考运价时使用；不按承运备注确认适用性，不发送到上游 API。' },
  company_code: { type: 'string', description: '可选。客户明确指定的航司 IATA 二字码，多个用英文逗号连接，如 QR,TK；中文航司名先转换为确认的代码。不得从报价返回或上一票推断。' },
  server_type: { enum: ['转飞', '直飞'], description: '客户明确要求的转飞或直飞' },
  transit_filter: { type: 'object', description: '可选，仅在 MCP 本地筛选 API 已返回的航程。include 为必须经过的中转机场，exclude 为不得经过的中转机场；includeMode 为 any（任选其一）或 all（全部经过）。机场使用三字码，不发送给上游 API。',
    properties: { include: { type: 'array', items: { type: 'string' } }, exclude: { type: 'array', items: { type: 'string' } }, includeMode: { enum: ['any', 'all'] } }, additionalProperties: false },
  route_options: { type: 'array', description: '可选，仅在 MCP 本地按多个互为替代的航程条件筛选上游原始报价；每个选项为直飞或带中转点限制的转飞，不发送到上游 API。',
    items: { type: 'object', properties: { kind: { enum: ['direct', 'transit'] },
      include: { type: 'array', items: { type: 'string' } }, exclude: { type: 'array', items: { type: 'string' } },
      includeMode: { enum: ['any', 'all'] } }, additionalProperties: false } },
  currency_filter: { type: 'string', description: '客户明确指定的报价币种 ISO 三字码；仅筛选 API 已返回的对应币种，不换算，不发送到上游 API。' },
  packing: { enum: Array.from(packingAliases.keys()), description: '可选。明确交货包装优先，其次由件数单位补全，如 PLT→托盘、cartons→纸箱；PCS、件、箱、PKG 或混装无法唯一映射时省略。' },
  customs: { enum: ['快件', '9610'], description: '客户明确指定的报关方式' },
  delivery_time: { type: 'string', format: 'date', description: '货好日期 yyyy-MM-dd' },
  all_content: { type: 'string', description: '仅传本次询价的客户原文。客户给出完整新询价时只传该条消息，同一票未完成的补充按时间顺序用换行连接。排除助理回复和之前的询价。' },
};
const required = ['destination', 'piece', 'gross_weight', 'volume', 'all_content'];
const requiredLabels = {
  destination: '目的地',
  piece: '件数',
  gross_weight: '总毛重',
  volume: '总体积（或完整尺寸明细）',
  all_content: '本票客户询价原文',
};
const apiRequestFields = [
  'origin', 'destination', 'piece', 'gross_weight', 'volume', 'cargo_type', 'company_code',
  'server_type', 'packing', 'customs', 'delivery_time', 'all_content',
];
const tool = {
  name: 'get_air_quote',
  description: '按本次客户确认的条件查询单一线路，all_content 只收本次客户询价及补充原文。quoted 和 no_quotes 均已完成查询，直接原样回复 customerReply；用户没有明确要求改查时结束本线路查询。只有 invalid_arguments 且能从本票原文修正参数时，才可按原条件修正后重试一次。quotes 为原始数据。',
  annotations: { readOnlyHint: true, openWorldHint: true },
  inputSchema: { type: 'object', properties, required, additionalProperties: false },
};
const filterTool = {
  name: 'filter_air_quote_result',
  description: '仅对本会话已保存的上游原始报价按条件重新筛选和排版，不调用上游报价 API，不产生新的实时价格。',
  annotations: { readOnlyHint: true, openWorldHint: false },
  inputSchema: { type: 'object', properties: { ...properties,
    snapshot_quotes: { type: 'array', description: '已保存的本票上游原始报价，仅用于本地重筛选。' },
    snapshot_expiry_date: { type: 'string', description: '原报价查询时的默认失效日期 yyyy-MM-dd。' },
    snapshot_filter: { type: 'object', description: '仅对原始报价逐行筛选，不发送到上游 API。',
      properties: { includeAirlines: { type: 'array', items: { type: 'string' } },
        excludeAirlines: { type: 'array', items: { type: 'string' } },
        includeOrigins: { type: 'array', items: { type: 'string' } },
        includeDestinations: { type: 'array', items: { type: 'string' } },
        includeRoutes: { type: 'array', items: { type: 'string' } },
        transferCategories: { type: 'array', items: { enum: TRANSFER_TAGS },
          description: '按中转备注类别筛选：ROUTE中转路径、CARGO货型条件、FEE操作文件费、SURCHARGE条件加价、RESTRICTION收货限制、NOTICE时效提示。' },
        transferCargos: { type: 'array', items: { enum: TRANSFER_CARGOS },
          description: '按中转备注涉及的货型筛选，如带电、锂电、电子烟、危险品。' },
        transferKeywords: { type: 'array', items: { type: 'string' },
          description: '按中转备注原文关键字筛选，如"不收电子烟""610元/票"。' },
        lowestOnly: { type: 'boolean' },
        plan_limit: { type: 'integer', minimum: 0, maximum: 100,
          description: '每个起运地展示的方案数量；0=全部，1=最低价，N=前N个，缺省=3。' } },
      additionalProperties: false } },
    required: [...required, 'snapshot_quotes'], additionalProperties: false },
};

function customerMessages(inquiry) {
  const blocks = inquiry.split(/^(客户|用户|助理|助手|机器人|AI助手)[：:]/m);
  if (blocks.length === 1) return [inquiry];

  const messages = [];
  for (let index = 1; index < blocks.length; index += 2) {
    const role = blocks[index];
    if (role !== '客户' && role !== '用户') continue;
    const message = blocks[index + 1].trim();
    if (message) messages.push(message);
  }
  return messages;
}

function resolvePacking(messages, pieces, suppliedPacking) {
  const explicitPattern = new RegExp(
    `(?:^|[\\s：:])(?:按|使用|采用|改为|改成|拆托后)?[ \\t]*(${packingPattern})(?![a-z])[ \\t]*(?:交货|出货|包装)|(?:包装|交货方式)[：:为是 \\t]*(${packingPattern})(?![a-z])`, 'gi');
  for (const message of messages.slice().reverse()) {
    const clauses = message.split(/[，,；;。\n]/);
    const labels = new Set();
    for (const clause of clauses) {
      if (/不|无|或|若|如果|如需|能否|是否|均可|都可|[?？]/.test(clause)) continue;
      for (const match of clause.matchAll(explicitPattern)) {
        labels.add(packingByAlias.get((match[1] || match[2]).toLowerCase()));
      }
    }
    if (labels.size) return labels.size === 1 ? labels.values().next().value : null;
  }

  const unitPattern = new RegExp(`(?:^|[^\\d.])([1-9]\\d*)[ \\t]*(${packingPattern})(?![a-z\\u4e00-\\u9fff])`, 'gi');
  for (const message of messages.slice().reverse()) {
    // Multiple packaging quantities can describe mixed cargo or inner/outer packaging.
    const matches = Array.from(message.matchAll(unitPattern));
    if (!matches.length) continue;
    if (/不|取消|或|若|如果|如需|能否|是否|均可|都可|[?？]/.test(message)) return null;
    if (matches.length !== 1 || Number(matches[0][1]) !== pieces) return null;
    return packingByAlias.get(matches[0][2].toLowerCase());
  }
  return suppliedPacking;
}

function validateTransitFilter(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)
    || Object.keys(value).some(key => !['include', 'exclude', 'includeMode'].includes(key)))
    throw new Error('中转点筛选条件无效。');
  const normalize = codes => {
    if (!Array.isArray(codes) || codes.length > 12 || codes.some(code =>
      typeof code !== 'string' || !/^[A-Za-z]{3}$/.test(code)))
      throw new Error('中转点需要机场三字码。');
    return [...new Set(codes.map(code => code.toUpperCase()))];
  };
  const include = normalize(value.include ?? []);
  const exclude = normalize(value.exclude ?? []);
  const includeMode = value.includeMode ?? 'any';
  if ((!include.length && !exclude.length) || !['any', 'all'].includes(includeMode)
    || include.some(code => exclude.includes(code)))
    throw new Error('中转点筛选条件冲突或为空。');
  return { include, exclude, includeMode };
}

function validateRouteOptions(value) {
  if (!Array.isArray(value) || value.length < 2 || value.length > 8)
    throw new Error('航程备选条件无效。');
  const options = value.map(option => {
    if (!option || typeof option !== 'object' || Array.isArray(option)
      || Object.keys(option).some(key => !['kind', 'include', 'exclude', 'includeMode'].includes(key)))
      throw new Error('航程备选条件无效。');
    if (option.kind === 'direct') {
      if (option.include != null && (!Array.isArray(option.include) || option.include.length)
        || option.exclude != null && (!Array.isArray(option.exclude) || option.exclude.length)
        || option.includeMode != null && option.includeMode !== 'any')
        throw new Error('直飞选项不能包含中转机场。');
      return { kind: 'direct', include: [], exclude: [], includeMode: 'any' };
    }
    if (option.kind !== 'transit') throw new Error('航程备选类型无效。');
    return { kind: 'transit', ...validateTransitFilter({ include: option.include,
      exclude: option.exclude, includeMode: option.includeMode }) };
  });
  if (options.filter(option => option.kind === 'direct').length > 1)
    throw new Error('直飞选项不能重复。');
  return options;
}

function validate(args) {
  if (!args || typeof args !== 'object' || Array.isArray(args)) throw new Error('需要对象形式的询价参数。');
  const missingFields = required.filter(field => {
    const value = args[field];
    return !Object.hasOwn(args, field) || value == null || (typeof value === 'string' && !value.trim());
  });
  if (missingFields.length) {
    const message = `请补充${missingFields.map(field => requiredLabels[field]).join('、')}。`;
    throw Object.assign(new Error(message), { missingFields });
  }
  const body = Object.fromEntries(Object.entries(properties).map(([field]) => [field, null]));
  for (const [field, value] of Object.entries(args)) {
    if (!Object.hasOwn(properties, field)) {
      throw new Error('存在未定义的询价字段。');
    }
    const schema = properties[field];
    if (schema.enum && !schema.enum.includes(value)) throw new Error(`${field} 不在允许范围内。`);
    if (schema.type === 'string' && (typeof value !== 'string' || !value.trim())) {
      throw new Error(`${field} 需要非空文本。`);
    }
    if (schema.type === 'integer' && (!Number.isInteger(value) || value < 1 || value > schema.maximum)) {
      throw new Error('件数需要为有效正整数。');
    }
    if (schema.type === 'number' && (!Number.isFinite(value) || value <= 0)) {
      throw new Error(`${field} 需要为有效正数。`);
    }
    if (schema.type === 'boolean' && typeof value !== 'boolean') throw new Error(`${field} 需要布尔值。`);
    if (field === 'transit_filter') {
      body[field] = validateTransitFilter(value);
      continue;
    }
    if (field === 'route_options') {
      body[field] = validateRouteOptions(value);
      continue;
    }
    if (field === 'cargo_filter') {
      if (!value || typeof value !== 'object' || Array.isArray(value)
        || Object.keys(value).some(key => !['lithiumSection', 'pi'].includes(key))
        || value.lithiumSection !== 'II'
        || value.pi != null && (typeof value.pi !== 'string' || !/^9\d{2}$/.test(value.pi)))
        throw new Error('锂电细类筛选条件无效。');
      body[field] = { lithiumSection: 'II', pi: value.pi ?? null };
      continue;
    }
    body[field] = typeof value === 'string' && field !== 'all_content' ? value.trim() : value;
  }
  if (body.company_code !== null) {
    const codes = body.company_code.split(',').map(code => code.trim().toUpperCase());
    if (codes.length > 20 || codes.some(code => !/^[A-Z0-9]{2}$/.test(code))) {
      throw new Error('company_code 需要航司二字码，多个代码用英文逗号分隔。');
    }
    body.company_code = [...new Set(codes)].join(',');
  }
  const messages = customerMessages(body.all_content);
  if (!messages.length) {
    throw Object.assign(new Error('请补充本票客户询价原文。'), { missingFields: ['all_content'] });
  }
  body.all_content = messages.join('\n');
  if (body.cargo_type === '普货') {
    const confirmed = messages.some(message => message.split(/[，,；;。\n]/).some(clause =>
      /普货|普通货物|general cargo/i.test(clause)
      && !/不|非|无|是否|能否|[?？]/.test(clause)));
    if (!confirmed) body.cargo_type = null;
  }
  body.packing = resolvePacking(messages, body.piece, body.packing);
  if (body.currency_filter != null) {
    body.currency_filter = body.currency_filter.toUpperCase();
    if (!/^[A-Z]{3}$/.test(body.currency_filter)) throw new Error('报价币种需要 ISO 三字码。');
  }
  if (body.route_options && (body.server_type || body.transit_filter))
    throw new Error('航程备选条件不能与单一飞行方式或必经中转条件同时使用。');
  if (body.server_type === '直飞' && body.transit_filter?.include.length)
    throw new Error('直飞与必须经过指定中转点互相冲突。');
  if (body.transit_filter && [body.destination, ...(body.origin?.split(',') ?? [])]
    .some(code => body.transit_filter.include.includes(code?.toUpperCase())
      || body.transit_filter.exclude.includes(code?.toUpperCase())))
    throw new Error('中转点不能与起运地或目的地相同。');
  if (body.route_options?.some(option => option.kind === 'transit'
    && [body.destination, ...(body.origin?.split(',') ?? [])]
      .some(code => [...option.include, ...option.exclude].includes(code?.toUpperCase()))))
    throw new Error('中转点不能与起运地或目的地相同。');
  const date = body.delivery_time;
  if (date && (!/^\d{4}-\d{2}-\d{2}$/.test(date) || !Number.isFinite(Date.parse(date))
    || new Date(date).toISOString().slice(0, 10) !== date)) {
    throw new Error('货好日期需要是有效的 yyyy-MM-dd 日期。');
  }
  return body;
}

function result(data, isError = false) {
  return { content: [{ type: 'text', text: JSON.stringify(data) }], isError };
}

const requestDateFormat = new Intl.DateTimeFormat('en', {
  timeZone: 'Asia/Shanghai',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

function defaultExpiryDate(requestedAt) {
  const parts = Object.fromEntries(requestDateFormat.formatToParts(requestedAt)
    .map(({ type, value }) => [type, value]));
  const expiry = new Date(Date.UTC(Number(parts.year), Number(parts.month) - 1, Number(parts.day) + 3));
  return expiry.toISOString().slice(0, 10);
}

function displayText(value) {
  if (typeof value !== 'string' && typeof value !== 'number') return '';
  return String(value).replace(/\s+/g, ' ').trim()
    .replace(/[\\`*_\[\]]|<(?=[a-z!/?])/gi, '\\$&');
}

function quotePriceUnit(quote) {
  const currency = displayText(quote.currency) || 'CNY';
  const legacyUnit = displayText(quote.unit).replace(/^\/+/, '') || 'KG';
  return displayText(quote.price_unit) || `${currency}/${legacyUnit}`;
}

function quoteDisplayedPrice(quote, price, priceUnit, chargeableWeight) {
  // An on-request rate has no number to sort or calculate. Show a clear prompt
  // instead of dropping the row; rank it after all numeric rates so plan limits
  // and the existing ranking of priced plans stay unchanged.
  if (/^单询$/u.test(price))
    return { text: '此线路价格请单询站点航线！', sortPrice: Number.MAX_SAFE_INTEGER };
  let priceText = `${price}${priceUnit}`;
  let sortPrice = Number(price);
  const transferFee = displayText(quote.transfer_fee);
  const minimumFee = displayText(quote.min_fee);
  const transferRate = Number(transferFee);
  const minimum = Number(minimumFee);
  if (transferRate > 0 && Number.isFinite(transferRate)) {
    const transferTotal = Number((chargeableWeight * transferRate).toPrecision(15));
    if (minimum > 0 && transferTotal > minimum) {
      const decimals = Math.max(price.match(/\.(\d+)$/)?.[1].length ?? 0,
        transferFee.match(/\.(\d+)$/)?.[1].length ?? 0);
      priceText = `${(Number(price) + transferRate).toFixed(Math.min(decimals, 100))}${priceUnit}`;
    } else {
      priceText += `+${transferFee}`;
      if (minimum > 0) priceText += `(MIN ${minimumFee})`;
    }
    if (/\/KG$/i.test(priceUnit))
      sortPrice += minimum > 0 ? Math.max(transferTotal, minimum) / chargeableWeight : transferRate;
  }

  const cabin = displayText(quote.cw_type);
  const aircraft = displayText(quote.jx_type);
  const qualifiers = [cabin, aircraft].filter(Boolean).join(' ');
  if (qualifiers) priceText += `   ${qualifiers}`;

  return { text: priceText, sortPrice };
}

function formatQuoteLine(quote, priceText) {
  return [displayText(quote.company_code), displayText(quote.weight_grade),
    displayText(quote.density), `**${priceText}**`].join('，');
}

function quoteExpiryDate(quote, fallbackExpiryDate) {
  return [quote.expiry_date, quote.expire_time, quote.expiry_time]
    .map(value => typeof value === 'string' ? value.match(/^(?:\d{4}-)?(\d{2}-\d{2})(?:$|[T ])/u)?.[1] : undefined)
    .find(Boolean) ?? fallbackExpiryDate.slice(5);
}

function formatPlanField(label, values) {
  const rowsByValue = new Map();
  for (const [index, value] of values.entries()) {
    const rows = rowsByValue.get(value) ?? [];
    rows.push(index + 1);
    rowsByValue.set(value, rows);
  }
  const valuesWithRows = [];
  for (const [value, rows] of rowsByValue) {
    if (!value) continue;
    valuesWithRows.push(rowsByValue.size === 1 ? value : `${value}（第 ${rows.join('、')} 行）`);
  }
  return valuesWithRows.length ? label + valuesWithRows.join(' / ') : '';
}

function airportCode(value) {
  return typeof value === 'string' && /^[a-z]{3}$/i.test(value.trim())
    ? value.trim().toUpperCase()
    : '';
}

// Inquiry cargo tokens for rule evaluation. Confirmed cargo_type wins; the
// customer text is scanned only for tokens the vocabulary knows, and negative
// statements ("不带电","无电池") suppress the matching positive token.
function inquiryCargos(body) {
  const cargos = [];
  const confirmed = displayText(body?.cargo_type);
  if (confirmed) cargos.push(confirmed);
  const text = displayText(body?.all_content);
  for (const cargo of TRANSFER_CARGOS) {
    if (!text.includes(cargo)) continue;
    const negated = new RegExp(`(?:不|无|非|没有)\\s*(?:含\\s*)?${cargo}`, 'u').test(text);
    if (!negated && !cargos.includes(cargo)) cargos.push(cargo);
  }
  return cargos;
}

// Transit airports of one rate row, derived from its own line only.
function lineTransits(quote) {
  const stops = displayText(quote?.line).split(/->|[\-–—→]/u).map(x => airportCode(x)).filter(Boolean);
  return stops.length > 2 ? stops.slice(1, -1) : [];
}

function flightType(quote, stops) {
  for (const value of [quote.server_type, quote.service_type]) {
    if (value === '直飞') return '直飞';
    if (value === '转飞' || value === '中转') return '转飞';
  }
  return stops.length > 1 && stops.every(airportCode) ? (stops.length === 2 ? '直飞' : '转飞') : '';
}

function transitStops(line, body) {
  if (typeof line !== 'string') return null;
  const stops = line.split(/\s*(?:->|[-–—→])\s*/u).map(stop => stop.trim().toUpperCase());
  if (stops.length < 2 || !stops.every(stop => /^[A-Z]{3}$/.test(stop))
    || stops.at(-1) !== body.destination.toUpperCase()
    || body.origin && !body.origin.split(',').map(code => code.toUpperCase()).includes(stops[0])) return null;
  return stops.slice(1, -1);
}

function filterByTransit(quotes, filter, body) {
  if (!filter) return { quotes, stats: null };
  let unknownRoutes = 0;
  const matched = quotes.filter(quote => {
    const intermediate = transitStops(quote?.line, body);
    if (intermediate === null) { unknownRoutes++; return false; }
    return !filter.exclude.some(code => intermediate.includes(code))
      && (!filter.include.length || (filter.includeMode === 'all'
        ? filter.include.every(code => intermediate.includes(code))
        : filter.include.some(code => intermediate.includes(code))));
  });
  return { quotes: matched, stats: { ...filter, received: quotes.length,
    matched: matched.length, unknownRoutes } };
}

function filterByRouteOptions(quotes, options, body) {
  if (!options) return { quotes, stats: null };
  let unknownRoutes = 0;
  const matched = quotes.filter(quote => {
    const intermediate = transitStops(quote?.line, body);
    if (intermediate === null) { unknownRoutes++; return false; }
    return options.some(option => option.kind === 'direct' ? intermediate.length === 0
      : intermediate.length > 0 && !option.exclude.some(code => intermediate.includes(code))
        && (!option.include.length || (option.includeMode === 'all'
          ? option.include.every(code => intermediate.includes(code))
          : option.include.some(code => intermediate.includes(code)))));
  });
  return { quotes: matched, stats: { received: quotes.length, matched: matched.length, unknownRoutes } };
}

function filterByCurrency(quotes, currency) {
  if (!currency) return quotes;
  return quotes.filter(quote => {
    const unit = displayText(quote?.price_unit).toUpperCase();
    const code = /^[A-Z]{3}(?=\/)/.exec(unit)?.[0] || displayText(quote?.currency).toUpperCase();
    return code === currency;
  });
}

function validateSnapshotFilter(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)
    || Object.keys(value).some(key => !['includeAirlines', 'excludeAirlines', 'includeOrigins',
      'includeDestinations', 'includeRoutes', 'transferCategories', 'transferCargos',
      'transferKeywords', 'lowestOnly', 'plan_limit'].includes(key)))
    throw new Error('原始报价筛选条件无效。');
  if (value.plan_limit != null && (!Number.isInteger(value.plan_limit)
    || value.plan_limit < 0 || value.plan_limit > 100))
    throw new Error('方案数量超出范围。');
  const codes = (key, pattern) => {
    const list = value[key] ?? [];
    if (!Array.isArray(list) || list.length > 20 || list.some(code =>
      typeof code !== 'string' || !pattern.test(code)))
      throw new Error('原始报价筛选代码无效。');
    return [...new Set(list.map(code => code.toUpperCase()))];
  };
  const includeAirlines = codes('includeAirlines', /^[A-Za-z0-9]{2}$/);
  const excludeAirlines = codes('excludeAirlines', /^[A-Za-z0-9]{2}$/);
  const includeOrigins = codes('includeOrigins', /^[A-Za-z]{3}$/);
  const includeDestinations = codes('includeDestinations', /^[A-Za-z]{3}$/);
  const includeRoutes = codes('includeRoutes', /^[A-Za-z]{3}(?:-[A-Za-z]{3}){1,7}$/);
  const transferList = (key, allowed) => {
    const list = value[key] ?? [];
    if (!Array.isArray(list) || list.length > 20 || list.some(item =>
      typeof item !== 'string' || item.length > 40 || (allowed && !allowed.includes(item))))
      throw new Error('中转备注筛选条件无效。');
    return [...new Set(list)];
  };
  const transferCategories = transferList('transferCategories', TRANSFER_TAGS);
  const transferCargos = transferList('transferCargos', TRANSFER_CARGOS);
  const transferKeywords = transferList('transferKeywords', null);
  if (includeAirlines.some(code => excludeAirlines.includes(code))
    || value.lowestOnly != null && typeof value.lowestOnly !== 'boolean')
    throw new Error('原始报价筛选条件冲突。');
  const lowestOnly = value.lowestOnly === true;
  // lowestOnly is the legacy alias for a single plan; explicit plan_limit wins.
  const planLimit = value.plan_limit != null ? value.plan_limit : (lowestOnly ? 1 : 3);
  return { includeAirlines, excludeAirlines, includeOrigins, includeDestinations,
    includeRoutes, transferCategories, transferCargos, transferKeywords, lowestOnly, planLimit };
}

function filterSnapshotQuotes(quotes, filter) {
  if (!filter) return quotes;
  return quotes.filter(quote => {
    const carrier = displayText(quote?.company_code).toUpperCase();
    const route = displayText(quote?.line).toUpperCase().replace(/\s*(?:->|[–—→-])\s*/gu, '-');
    const stops = route.split('-');
    if ((filter.includeAirlines.length && !filter.includeAirlines.includes(carrier))
      || filter.excludeAirlines.includes(carrier)
      || (filter.includeOrigins.length && !filter.includeOrigins.includes(stops[0]))
      || (filter.includeDestinations.length && !filter.includeDestinations.includes(stops.at(-1)))
      || (filter.includeRoutes.length && !filter.includeRoutes.includes(route))) return false;
    if (filter.transferCategories.length || filter.transferCargos.length || filter.transferKeywords.length) {
      const parsed = parseTransferRemarks(quote?.tran_remarks);
      if (!matchesTransferFilter(parsed, { categories: filter.transferCategories,
        cargos: filter.transferCargos, keywords: filter.transferKeywords })) return false;
    }
    return true;
  });
}

function noTransitMatchReply(filter) {
  const wanted = filter.include.length ? `仅保留经 ${filter.include.join(' / ')} 的方案` : '';
  const avoided = filter.exclude.length ? `排除经 ${filter.exclude.join(' / ')} 的方案` : '';
  return `上游已返回报价，但没有可确认符合中转点要求的方案（${[wanted, avoided].filter(Boolean).join('；')}）。可调整条件后重新询价；本次未展示不符合或航程不明确的报价。`;
}

function renderResult(body, rawQuotes, expiry, requestParameters, snapshotFilter) {
  const selected = filterSnapshotQuotes(rawQuotes, snapshotFilter);
  const routeFiltered = filterByRouteOptions(selected, body.route_options, body);
  const filtered = filterByTransit(routeFiltered.quotes, body.transit_filter, body);
  const currencyMatched = filterByCurrency(filtered.quotes, body.currency_filter);
  const extra = requestParameters ? { requestParameters } : {};
  if (snapshotFilter && !selected.length)
    return result({ status: 'no_quotes', customerReply: '本次报价 API 返回的原始结果中没有符合筛选条件的价格。',
      quotes: rawQuotes, defaultExpiryDate: expiry, ...extra });
  if (body.transit_filter && filtered.quotes.length === 0)
    return result({ status: 'no_quotes', customerReply: noTransitMatchReply(body.transit_filter),
      quotes: rawQuotes, localFilter: filtered.stats, ...extra });
  if (body.route_options && routeFiltered.quotes.length === 0)
    return result({ status: 'no_quotes', customerReply: '上游已返回报价，但没有可确认符合所选直飞或中转航程条件的方案。',
      quotes: rawQuotes, localFilter: routeFiltered.stats, defaultExpiryDate: expiry, ...extra });
  if (body.currency_filter && currencyMatched.length === 0)
    return result({ status: 'no_quotes', customerReply: `上游已返回报价，但没有可确认的 ${body.currency_filter} 价格；本次未展示其他币种。`,
      quotes: rawQuotes, defaultExpiryDate: expiry, ...extra });
  const requirement = body.base_rate_only ? { lithiumSectionTwo: false, pi: [], dangerousClassNine: false, active: false }
    : body.cargo_filter
    ? { lithiumSectionTwo: true, pi: body.cargo_filter.pi ? [body.cargo_filter.pi] : [],
      dangerousClassNine: false, active: true }
    : customerCargoRequirement(body.all_content);
  const applicable = currencyMatched.filter(quote => {
    const parsed = interpretRemarks(quote?.fees_remarks);
    if (!body.base_rate_only && cargoRemarkMismatch(parsed, requirement, body)) return false;
    return !requirement.active || remarkApplicability(requirement, parsed) === 'confirmed';
  });
  if (requirement.active && !applicable.length && requirement.lithiumSectionTwo && !requirement.pi.length
    && currencyMatched.some(quote => interpretRemarks(quote?.fees_remarks).restrictions
      .some(rule => rule.isLithium && rule.isSectionTwo && rule.only && rule.pi.length)))
    return result({ status: 'needs_cargo_details', missingCargoFields: ['pi'],
      customerReply: '已查到运价，但备注限定了锂电包装指令。请提供本票已确认的 PI 编号（例如运输文件上的编号），以便判断适用价格；如无法确认，可回复“仅查基础运价”。',
      quotes: rawQuotes, defaultExpiryDate: expiry, ...extra });
  if ((requirement.active || body.cargo_type === '温控') && !applicable.length)
    return result({ status: 'no_quotes', customerReply: '上游已返回运价，但备注中没有可确认符合本票货物条件的价格；请补充具体分类或与航线确认。',
      quotes: rawQuotes, ...extra });

  // L4: apply high-confidence transfer-note rules to this inquiry. This is an
  // additional local filter layered on top of the existing cargo/snapshot
  // filters; it never sends anything upstream. Base-rate-only bypasses rules.
  const ruleContextFor = quote => ({ cargos: inquiryCargos(body), transit: lineTransits(quote),
    destination: airportCode(body.destination), content: displayText(body.all_content) });
  const ruleApplicable = body.base_rate_only ? applicable
    : applicable.filter(quote => !evaluateTransferRules(quote?.tran_remarks, ruleContextFor(quote)).exclude);
  const excludedByRule = applicable.length - ruleApplicable.length;
  if (excludedByRule && !ruleApplicable.length)
    return result({ status: 'no_quotes', customerReply: '已查到运价，但中转备注明确不适用于本票货物或线路，本次未展示这些价格；可调整货物条件或与航线确认。',
      quotes: rawQuotes, localFilter: { excludedByTransferRule: excludedByRule }, ...extra });

  if ((snapshotFilter?.planLimit === 1 || snapshotFilter?.lowestOnly)
    && new Set(applicable.filter(quote => displayText(quote?.price)
    && Number.isFinite(Number(quote.price))).map(quote =>
    quotePriceUnit(quote).replace(/\s+/g, '').toUpperCase())).size > 1)
    return result({ status: 'no_quotes', customerReply: '本次报价包含不同价格单位，无法直接比较最低价；请指定要比较的币种和计价单位。',
      quotes: rawQuotes, defaultExpiryDate: expiry, ...extra });
  const customerReply = formatQuoteReply(body, ruleApplicable, expiry, snapshotFilter?.planLimit ?? 3,
    ruleContextFor, excludedByRule);
  if (customerReply === null) return result({ ...noQuotes, quotes: rawQuotes, ...extra });
  if (!customerReply) return result({ status: 'unexpected_response', ...extra }, true);
  return result({ status: 'quoted', customerReply, quotes: rawQuotes,
    ...(filtered.stats || routeFiltered.stats ? { localFilter: filtered.stats ?? routeFiltered.stats } : {}),
    defaultExpiryDate: expiry, ...extra });
}

function filterSavedQuote(args) {
  if (!args || typeof args !== 'object' || Array.isArray(args)
    || !Array.isArray(args.snapshot_quotes) || args.snapshot_quotes.length > 500
    || JSON.stringify(args.snapshot_quotes).length > 131072
    || args.snapshot_quotes.some(row => !row || typeof row !== 'object' || Array.isArray(row)))
    return result({ status: 'invalid_arguments', message: '已保存的报价结果不可用。' }, true);
  const { snapshot_quotes: rawQuotes, snapshot_expiry_date: expiry,
    snapshot_filter: selection, ...quoteArgs } = args;
  try {
    const body = validate(quoteArgs);
    if (expiry != null && (typeof expiry !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(expiry)))
      throw new Error('原报价失效日期无效。');
    return renderResult(body, rawQuotes, expiry ?? defaultExpiryDate(new Date()),
      undefined, selection == null ? null : validateSnapshotFilter(selection));
  } catch (error) {
    return result({ status: 'invalid_arguments', message: error.message }, true);
  }
}

function selectPlans(plans, requestedFlightType, limit = 3) {
  const unitOrder = new Map();
  for (const { unit } of plans) {
    if (!unitOrder.has(unit)) unitOrder.set(unit, unitOrder.size);
  }
  const comparePrice = (a, b) => unitOrder.get(a.unit) - unitOrder.get(b.unit) || a.sortPrice - b.sortPrice;
  const ranked = plans.slice().sort((a, b) =>
    Number(b.availability) - Number(a.availability) || comparePrice(a, b));

  const selected = new Set();
  // Keep one direct + one connecting plan only when there is room for more than one.
  if (limit !== 1 && !requestedFlightType && !ranked[0].availability) {
    const direct = ranked.find(plan => plan.type === '直飞');
    const connecting = ranked.find(plan => plan.type === '转飞');
    if (direct && connecting) {
      selected.add(direct);
      selected.add(connecting);
    }
  }
  for (const plan of ranked) {
    if (limit > 0 && selected.size >= limit) break;
    selected.add(plan);
  }
  return ranked.filter(plan => selected.has(plan)).sort(comparePrice);
}

// Upstream repeats the same remark per rate row with inconsistent full/half-width
// punctuation and line breaks. Compare normalized text so these rows share one
// heading remark, while genuinely different remarks stay on their own rows.
const remarkKey = value => displayText(value).normalize('NFKC').replace(/\s+/gu, '');

function formatPlan({ label, rows }, index) {
  const schedule = formatPlanField('', rows.map(row => row.schedule));
  const expiry = formatPlanField('失效日期 ', rows.map(row => row.expiry));
  const firstKey = remarkKey(rows[0]?.remark);
  const sharedRemark = firstKey && rows.every(row => remarkKey(row.remark) === firstKey)
    ? rows[0].remark : '';
  const firstTransferKey = remarkKey(rows[0]?.transferRemark);
  const sharedTransfer = firstTransferKey && rows.every(row => remarkKey(row.transferRemark) === firstTransferKey)
    ? rows[0].transferRemark : '';
  const heading = [label, schedule, expiry, sharedRemark && `备注：${sharedRemark}`,
    sharedTransfer && `中转备注：${sharedTransfer}`].filter(Boolean).join('　');
  const title = `**方案 ${index + 1}｜${heading}**`;
  const showEffectiveTimes = new Set(rows.map(row => row.effectiveAt)).size > 1;
  const details = rows.map(({ text, effectiveAt, remark, transferRemark }) => [text,
    !sharedRemark && remark ? `备注：${remark}` : '',
    !sharedTransfer && transferRemark ? `中转备注：${transferRemark}` : '',
    showEffectiveTimes && effectiveAt ? `生效时间 ${effectiveAt}` : ''].filter(Boolean).join('　'));
  return [title, ...details].join('  \n');
}

// L4 display helper: render cargo-conditioned fees under the inquiry cargo,
// and route/warehouse-conditioned fees under their own scene label. A Swissport
// route fee is never presented as a cargo surcharge. No rule match -> empty
// (omit the transfer note entirely; no verbatim fallback).
function transferRemarkDisplay(ruleEval, body) {
  const items = ruleEval?.surchargeItems || [];
  if (!items.length) return '';
  // Show the fee name together with the amount ("文件费150/BL"), not a bare
  // number. Named items key on feeName+raw so two distinct fees sharing an
  // amount are not collapsed; unnamed items fall back to the raw amount.
  const feeText = i => i.feeName ? `${i.feeName}${i.raw}` : i.raw;
  const parts = [];
  const cargoItems = items.filter(i => i.type !== 'scope');
  const scopeItems = items.filter(i => i.type === 'scope');
  if (cargoItems.length) {
    const matchedCargo = inquiryCargos(body).find(c => ['锂电', '带电', '电池', '电子烟', '危险品'].includes(c))
      || cargoItems[0].cargo;
    const named = [...new Map(cargoItems.map(i => [`${i.feeName}|${i.raw}`, feeText(i)])).values()];
    parts.push(`${matchedCargo ? matchedCargo + '加收 ' : ''}${named.join('、')}`);
  }
  const byLabel = new Map();
  for (const item of scopeItems) {
    const label = item.label || '线路';
    const bucket = byLabel.get(label) || new Map();
    bucket.set(`${item.feeName}|${item.raw}`, feeText(item));
    byLabel.set(label, bucket);
  }
  for (const [label, bucket] of byLabel) parts.push(`${label}条件 ${[...bucket.values()].join('、')}`);
  return parts.join('；');
}

function formatQuoteReply(body, quotes, fallbackExpiryDate, planLimit = 3, ruleContextFor = null, excludedByRule = 0) {
  const plans = new Map();
  const ratio = body.gross_weight / body.volume;
  const chargeableWeight = Math.max(body.gross_weight, Number((body.volume * 167).toPrecision(15)));
  let hasNumericPrice = false;
  for (const quote of quotes) {
    const price = displayText(quote?.price);
    if (!price) continue;
    const onRequest = /^单询$/u.test(price);
    // On-request rates carry no number but must still be shown as a prompt.
    // Other non-numeric values remain excluded, and hasNumericPrice keeps its
    // original meaning so the no-quote fallback is unchanged.
    if (!onRequest && !Number.isFinite(Number(price))) continue;
    if (!onRequest) hasNumericPrice = true;

    const carrier = displayText(quote.company_code);
    const route = displayText(quote.line);
    const stops = route.split(/->|[\-–—→]/u);
    const type = flightType(quote, stops);
    if (body.server_type && type && type !== body.server_type) continue;
    const availability = displayText(quote.bw_infos);
    const priceUnit = quotePriceUnit(quote);
    const displayedPrice = quoteDisplayedPrice(quote, price, priceUnit, chargeableWeight);

    // Without both identifying fields, keep the row separate.
    const key = carrier && route
      ? JSON.stringify([carrier.toUpperCase(), route.toUpperCase().replace(/\s*-\s*/g, '-')])
      : Symbol();
    let plan = plans.get(key);
    if (!plan) {
      const label = [carrier || displayText(quote.service_type), route].filter(Boolean).join('　');
      // The API puts the most suitable rate first within each carrier and route.
      const unit = priceUnit.replace(/\s+/g, '').toUpperCase();
      plan = { label, stops, type, rows: [], availability: Boolean(availability),
        sortPrice: displayedPrice.sortPrice, unit };
      plans.set(key, plan);
    }
    const frequency = displayText(quote.frequency);
    // L4 display: a transfer note is shown only when a rule actually matches
    // this inquiry (e.g. "锂电加收 610元/票"). If nothing matches, the note is
    // omitted entirely — no verbatim fallback. Matching/exclusion logic is
    // unchanged; this only governs customer-facing display.
    const ruleEval = ruleContextFor ? evaluateTransferRules(quote?.tran_remarks, ruleContextFor(quote)) : null;
    const transferRemark = transferRemarkDisplay(ruleEval, body);
    const feeRemark = visibleRemarkDisplay(interpretRemarks(quote.fees_remarks), body).map(displayText);
    // Scene-conditioned fees in fees_remarks are shown with their own condition
    // label. Cargo-conditioned fees stay hidden. De-duplicate against the legacy
    // display pass so a phrase never appears twice.
    const sceneFees = ruleContextFor ? priceRemarkSceneFees(quote?.fees_remarks, ruleContextFor(quote)) : [];
    const remark = [...new Set([...feeRemark, ...sceneFees])].join('；');
    plan.rows.push({
      text: formatQuoteLine(quote, displayedPrice.text),
      remark,
      transferRemark,
      schedule: availability || (frequency && `频率 ${frequency}`),
      effectiveAt: displayText(quote.effect_time),
      expiry: quoteExpiryDate(quote, fallbackExpiryDate),
    });
  }
  if (!plans.size) return hasNumericPrice ? null : '';

  const plansByOrigin = new Map();
  for (const plan of plans.values()) {
    const origin = plan.stops.length > 1 ? airportCode(plan.stops[0]) : '';
    const group = plansByOrigin.get(origin) ?? [];
    group.push(plan);
    plansByOrigin.set(origin, group);
  }
  const density = Math.ceil(ratio);
  const cargo = `货物：${body.piece} 件 · ${body.gross_weight} kg · ${body.volume} m³ · 计费重 ${chargeableWeight} kg  比重 1:${density}`;
  const blocks = Array.from(plansByOrigin, ([originCode, group]) => {
    const displayedPlans = selectPlans(group, body.server_type, planLimit);
    const destinationCodes = new Set(displayedPlans
      .filter(plan => plan.stops.length > 1)
      .map(plan => airportCode(plan.stops.at(-1))).filter(Boolean));
    const origin = originCode || (plansByOrigin.size === 1 && airportCode(body.origin)) || '—';
    const destination = airportCode(body.destination) || [...destinationCodes].join(' / ') || '—';
    const heading = `**空运报价｜${origin} → ${destination}**`;
    return [`${heading}  \n${cargo}`, ...displayedPlans.map(formatPlan)].join('\n\n');
  });
  const footer = '以上为参考报价，实际舱位情况请与航线确认·';
  const exclusionNote = excludedByRule ? `另有 ${excludedByRule} 条报价因中转备注不适用本票货物或线路未展示。` : '';
  return [...blocks, exclusionNote, footer].filter(Boolean).join('\n\n');
}

async function quote(args) {
  const requestedAt = new Date();
  let body;
  try {
    body = validate(args);
  } catch (error) {
    return result({ status: 'invalid_arguments', message: error.message, missingFields: error.missingFields }, true);
  }
  let key = process.env.AIR_QUOTE_PL_KEY?.trim();
  if (!key) {
    try {
      key = readFileSync(new URL('./.air-quote-key', import.meta.url), 'utf8').trim();
    } catch {
      return result({ status: 'missing_credentials', message: '报价接口凭证未配置。' }, true);
    }
  }
  if (!key || key === '${AIR_QUOTE_PL_KEY}') {
    return result({ status: 'missing_credentials', message: '报价接口凭证未配置。' }, true);
  }
  const requestParameters = Object.fromEntries(apiRequestFields.map(field => [field, body[field]]));
  try {
    const response = await fetch(endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', plKey: key },
      body: JSON.stringify(requestParameters),
      signal: AbortSignal.timeout(35000),
      redirect: 'error',
    });
    if (!response.ok) return result({ status: 'http_error', httpStatus: response.status, requestParameters }, true);
    const payload = await response.json();
    if (payload?.code === 0 && payload.msg?.trim?.() === '暂无相关运价') {
      return result({ ...noQuotes, requestParameters });
    }
    if (payload?.code !== 1) return result({ status: 'api_error', message: payload?.msg, requestParameters }, true);
    if (!Array.isArray(payload.data)) return result({ status: 'unexpected_response', requestParameters }, true);
    if (!payload.data.length) return result({ ...noQuotes, requestParameters });
    return renderResult(body, payload.data, defaultExpiryDate(requestedAt), requestParameters);
  } catch (error) {
    if (error instanceof SyntaxError) return result({ status: 'unexpected_response', requestParameters }, true);
    return result({
      status: error.name === 'TimeoutError' ? 'timeout' : 'connection_error',
      reason: error.cause?.code,
      requestParameters,
    }, true);
  }
}

const versions = ['2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25'];
function send(id, response) {
  process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id, ...response }) + '\n');
}

async function handle(line) {
  let request;
  try {
    request = JSON.parse(line.trim());
  } catch {
    send(null, { error: { code: -32700, message: 'Parse error' } });
    return;
  }
  if (request?.jsonrpc !== '2.0' || typeof request.method !== 'string') {
    send(request?.id ?? null, { error: { code: -32600, message: 'Invalid request' } });
    return;
  }
  if (!Object.hasOwn(request, 'id')) return;
  const { id, method, params } = request;
  switch (method) {
    case 'initialize':
      send(id, { result: {
        protocolVersion: versions.includes(params?.protocolVersion) ? params.protocolVersion : versions.at(-1),
        capabilities: { tools: {} },
        serverInfo: { name: 'air-quote', version: '1.0.19' },
      } });
      break;
    case 'ping':
      send(id, { result: {} });
      break;
    case 'tools/list':
      send(id, { result: { tools: [tool, filterTool] } });
      break;
    case 'tools/call':
      if (params?.name !== tool.name && params?.name !== filterTool.name) {
        send(id, { error: { code: -32602, message: 'Unknown tool' } });
        break;
      }
      send(id, { result: params.name === tool.name
        ? await quote(params.arguments) : filterSavedQuote(params.arguments) });
      break;
    default:
      send(id, { error: { code: -32601, message: 'Method not found' } });
  }
}

createInterface({ input: process.stdin, crlfDelay: Infinity }).on('line', (line) => {
  if (line.trim()) void handle(line);
});
