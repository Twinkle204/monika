'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { parseEnv } = require('node:util')
const root = path.resolve(__dirname, '../../..')
const emotionDefaults = { EMOTION_DURATION: 'natural', EMOTION_VOICE: 'true', EMOTION_ONLINE: 'false', SHOW_FAMILIARITY: 'false' }
function emotionConfig(env) {
  const { EMOTION_DURATION: duration, EMOTION_VOICE: voice, EMOTION_ONLINE: online, SHOW_FAMILIARITY: show } = { ...emotionDefaults, ...env }
  const seconds = { off: 0, short: 120, natural: 600, long: 1800 }[duration]
  if (!Number.isFinite(seconds) || ![voice, online, show].every(x => ['true','false'].includes(x)))
    throw Error('请选择有效的情绪时长和联动选项')
  return { seconds, voice: voice === 'true', online: online === 'true', show: show === 'true' }
}
const proactiveDefaults = {
  PROACTIVE_ENABLED: 'true', PROACTIVE_VOICE: 'true', PROACTIVE_MINUTES: '30',
  PROACTIVE_DAILY_LIMIT: '8', QUIET_START: '22:00', QUIET_END: '08:00'
}

function proactiveConfig(env) {
  const values = { ...proactiveDefaults, ...env }
  const { PROACTIVE_ENABLED: enabled, PROACTIVE_VOICE: voice, QUIET_START: start, QUIET_END: end } = values
  const minutes = Number(values.PROACTIVE_MINUTES), limit = Number(values.PROACTIVE_DAILY_LIMIT)
  if (![enabled, voice].every(x => ['true','false'].includes(x))) throw Error('请选择有效的主动交流开关')
  if (!Number.isInteger(minutes) || minutes < 5 || minutes > 240) throw Error('主动交流间隔应在 5 到 240 分钟之间')
  if (!Number.isInteger(limit) || limit < 1 || limit > 24) throw Error('每日上限应在 1 到 24 次之间')
  if (![start, end].every(x => /^([01]\d|2[0-3]):[0-5]\d$/.test(x))) throw Error('免打扰时间请填写为 24 小时制，例如 22:00')
  return { enabled: enabled === 'true', voice: voice === 'true', minutes, limit, start, end }
}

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
  tts.provider = provider('TTS_PROVIDER', ['system', 'monika', 'api', 'off'])
  tts.voice = env.TTS_VOICE || ''
  tts.rate = number('TTS_RATE', 1, 0.5, 2)
  tts.pitch = number('TTS_PITCH', 1, 0.5, 2)
  if (tts.provider === 'api' && !tts.voice) tts.issue ||= 'TTS 缺少 TTS_VOICE'
  if (llm.issue) notices.push(llm.issue + '，仅本地陪伴')
  if (vision.issue) notices.push(vision.issue)
  if (stt.provider === 'api' && stt.issue) notices.push(stt.issue + (stt.dir ? '，将尝试本地识别' : ''))
  if (stt.provider === 'local' && !stt.dir) notices.push('本地识别需要 WHISPER_MODEL_DIR')
  if (tts.provider === 'api' && tts.issue) notices.push(tts.issue)
  let emotion, proactive
  try { emotion = emotionConfig(env) }
  catch (e) {
    notices.push(e.message + '，已使用默认情绪设置')
    emotion = emotionConfig({})
  }
  try { proactive = proactiveConfig(env) }
  catch (e) {
    notices.push(e.message + '，已暂停主动交流')
    proactive = proactiveConfig({ PROACTIVE_ENABLED: 'false' })
  }
  return {
    llm, vision, stt, tts, notices, proactive, emotion,
    name: (env.USER_NAME || '').slice(0, 50),
    turns: Math.floor(number('RECENT_TURNS', 10, 1, 100)),
    timeout: number('API_TIMEOUT_SECONDS', 45, 3, 300) * 1000,
    enabled: false,
    private: env.PRIVATE_MODE === 'true',
    autoTranslate: env.AUTO_TRANSLATE_JA !== 'false',
    interval: number('SCREEN_INTERVAL_SECONDS', 10, 3, 3600) * 1000,
    exclude: env.SCREEN_EXCLUDE ?? 'WeChat,Weixin,微信,QQ,Telegram,Discord,Slack,Teams,飞书,钉钉,Bitwarden,KeePass,1Password,.env',
    ptt: (env.PTT_KEY || 'F8').toUpperCase(), stop: env.STOP_KEY || 'F9'
  }
}
module.exports = { root, config, proactiveDefaults, proactiveConfig, emotionDefaults, emotionConfig }
