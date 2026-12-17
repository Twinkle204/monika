'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { parseEnv } = require('node:util')
const root = path.resolve(__dirname, '../../..')

function config(env) {
  const notices = []
  if (!env) {
    try {
      env = parseEnv(fs.readFileSync(path.join(root, '.env'), 'utf8'))
    } catch {
      env = {}
      notices.push('请在项目根目录配置 .env')
    }
  }
  function number(name, fallback, min, max) {
    const n = Number(env[name] || fallback)
    if (Number.isFinite(n) && n >= min && n <= max) return n
    notices.push(name + ' 超出范围，已使用默认值')
    return fallback
  }
  function provider(name, options) {
    const value = env[name] || options[0]
    if (options.includes(value)) return value
    notices.push(name + ' 无效，已停用')
    return 'off'
  }
  function api(prefix) {
    const base = (env[prefix + '_BASE_URL'] || '').trim().replace(/\/+$/, '')
    const key = (env[prefix + '_API_KEY'] || '').trim()
    const model = (env[prefix + '_MODEL'] || '').trim()
    const missing = ['BASE_URL', 'API_KEY', 'MODEL'].filter(k => !env[prefix + '_' + k]?.trim())
    let issue = missing.length ? prefix + ' 缺少 ' + missing.join('、') : ''
    if (!issue) {
      try {
        const url = new URL(base)
        if (url.username || url.password || url.search || url.hash ||
            !(url.protocol === 'https:' || (url.protocol === 'http:' &&
              ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)))) throw Error()
      } catch { issue = prefix + '_BASE_URL 需为 HTTPS 或本机 HTTP 地址' }
    }
    return { base, key, model, issue }
  }
  const llm = api('LLM'), vision = api('VISION'), stt = api('STT'), tts = api('TTS')
  stt.provider = provider('STT_PROVIDER', ['api', 'local', 'off'])
  stt.language = env.STT_LANGUAGE || 'zh'
  stt.python = env.WHISPER_PYTHON || 'python'
  if (/[\\/]/.test(stt.python)) stt.python = path.resolve(root, stt.python)
  stt.dir = env.WHISPER_MODEL_DIR ? path.resolve(root, env.WHISPER_MODEL_DIR) : ''
  tts.provider = provider('TTS_PROVIDER', ['system', 'api', 'off'])
  tts.voice = env.TTS_VOICE || ''
  tts.rate = number('TTS_RATE', 1, 0.5, 2)
  tts.pitch = number('TTS_PITCH', 1, 0.5, 2)
  if (tts.provider === 'api' && !tts.voice) tts.issue ||= 'TTS 缺少 TTS_VOICE'
  if (llm.issue) notices.push(llm.issue + '，仅本地陪伴')
  if (vision.issue) notices.push(vision.issue)
  if (stt.provider === 'api' && stt.issue) notices.push(stt.issue + (stt.dir ? '，将尝试本地识别' : ''))
  if (stt.provider === 'local' && !stt.dir) notices.push('本地识别需要 WHISPER_MODEL_DIR')
  if (tts.provider === 'api' && tts.issue) notices.push(tts.issue)
  return {
    llm, vision, stt, tts, notices,
    name: (env.USER_NAME || '').slice(0, 50),
    turns: Math.floor(number('RECENT_TURNS', 10, 1, 100)),
    timeout: number('API_TIMEOUT_SECONDS', 45, 3, 300) * 1000,
    enabled: false,
    private: env.PRIVATE_MODE === 'true',
    interval: number('SCREEN_INTERVAL_SECONDS', 10, 3, 3600) * 1000,
    exclude: env.SCREEN_EXCLUDE ?? 'WeChat,Weixin,微信,QQ,Telegram,Discord,Slack,Teams,飞书,钉钉,Bitwarden,KeePass,1Password,.env',
    ptt: (env.PTT_KEY || 'F8').toUpperCase(), stop: env.STOP_KEY || 'F9'
  }
}
module.exports = { root, config }
