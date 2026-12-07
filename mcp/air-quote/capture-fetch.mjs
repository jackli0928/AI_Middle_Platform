globalThis.fetch = async (_url, options) => {
  const body = JSON.parse(options.body);
  process.stderr.write(JSON.stringify({ origin: body.origin, destination: body.destination,
    cargo_type: body.cargo_type, company_code: body.company_code, all_content: body.all_content }) + '\n');
  return { ok: true, json: async () => ({ code: 0, msg: '暂无相关运价' }) };
};
