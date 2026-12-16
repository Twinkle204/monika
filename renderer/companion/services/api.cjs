'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { root } = require('./config.cjs')

// Only explicitly authored messages reach logs and the UI.
class Notice extends Error {}
function report(area, error) {
  const message = error instanceof Notice ? error.message : '操作失败，请检查本机环境或服务配置'
  try {
    const dir = path.join(root, process.argv.includes('--smoke') ? '.tmp/verification/logs' : 'logs')
    fs.mkdirSync(dir, { recursive: true })
    fs.appendFileSync(path.join(dir, 'monika.log'), new Date().toISOString() + ' ' + area + ' ' + message + '\n')
  } catch { /* A read-only log directory must not interrupt chat. */ }
  return area + ' · ' + message
}

async function request(api, route, data, timeout, read, cancel) {
  if (api.issue) throw new Notice(api.issue)
  const limit = AbortSignal.timeout(timeout)
  const signal = cancel ? AbortSignal.any([cancel, limit]) : limit
  const headers = { Authorization: 'Bearer ' + api.key }
  let body = data
  if (!(data instanceof FormData)) {
    headers['Content-Type'] = 'application/json'
    body = JSON.stringify({ ...data, model: api.model })
  }
  try {
    const res = await fetch(api.base + route, { method: 'POST', body, headers, signal, redirect: 'error' })
    if (!res.ok) {
      await res.body?.cancel()
      const hint = { 401: '检查密钥', 403: '检查权限', 404: '检查地址或模型', 429: '请求过多或额度不足' }
      throw new Notice('HTTP ' + res.status + '，' + (hint[res.status] || '请检查接口和模型配置'))
    }
    return await read(res)
  } catch (error) {
    if (error instanceof Notice) throw error
    if (limit.aborted) throw new Notice('请求超时，请稍后再试')
    if (signal.aborted) throw new Notice('已取消')
    if (error instanceof SyntaxError) throw new Notice('服务返回了无效 JSON')
    throw new Notice('连接失败，请检查网络和接口地址')
  }
}

function object(text) {
  try {
    const result = JSON.parse(text.trim().replace(/^```(?:json)?\s*/i, '').replace(/\s*```$/, ''))
    if (result && typeof result === 'object' && !Array.isArray(result)) return result
  } catch {}
  throw new Notice('模型未按要求返回 JSON，请重试或更换模型')
}
module.exports = { Notice, report, request, object }
