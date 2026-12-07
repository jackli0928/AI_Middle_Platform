globalThis.fetch = async (_url, options) => {
  const body = JSON.parse(options.body);
  process.stderr.write(JSON.stringify({ origin: body.origin, destination: body.destination,
    cargo_type: body.cargo_type, company_code: body.company_code, all_content: body.all_content }) + '\n');
  if (body.all_content.startsWith('transit-test')) return { ok: true, json: async () => ({ code: 1, data: [
    { company_code: 'BR', line: 'SZX-TPE-SIN', price: '40.5', price_unit: 'CNY/KG', weight_grade: '+300', bw_infos: 'DAILY' },
    { company_code: 'QR', line: 'SZX-DOH-SIN', price: '41', price_unit: 'CNY/KG', weight_grade: '+300', bw_infos: 'DAILY' },
    { company_code: 'SQ', line: 'SZX-SIN', price: '42', price_unit: 'CNY/KG', weight_grade: '+300', bw_infos: 'DAILY' },
    { company_code: 'XX', line: 'SZX-TPE-DOH-SIN', price: '43', price_unit: 'CNY/KG', weight_grade: '+300', bw_infos: 'DAILY' },
    { company_code: 'ZZ', line: '航程未确认', price: '39', price_unit: 'CNY/KG', weight_grade: '+300', bw_infos: 'DAILY' },
  ] }) };
  return { ok: true, json: async () => ({ code: 0, msg: '暂无相关运价' }) };
};
