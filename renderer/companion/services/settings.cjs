'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { execFileSync } = require('node:child_process')
const { config, proactiveDefaults, proactiveConfig, emotionDefaults, emotionConfig } = require('./config.cjs')
const { Notice } = require('./api.cjs')

const services = ['LLM', 'VISION', 'STT', 'TTS']
const defaults = {
  ...proactiveDefaults, ...emotionDefaults,
  USER_NAME: '', RECENT_TURNS: '10', API_TIMEOUT_SECONDS: '45', PRIVATE_MODE: 'false', AUTO_TRANSLATE_JA: 'true',
  PTT_KEY: 'F8', STOP_KEY: 'F9', SCREEN_INTERVAL_SECONDS: '10', SCREEN_EXCLUDE: config({}).exclude,
  STT_PROVIDER: 'api', STT_LANGUAGE: 'zh', WHISPER_MODEL_DIR: '',
  TTS_PROVIDER: 'system', TTS_VOICE: '', TTS_RATE: '1', TTS_PITCH: '1'
}
for (const s of services) {
  defaults[s + '_BASE_URL'] = ''
  defaults[s + '_MODEL'] = ''
}

// Only send data through stdin. Windows protects each key for the current user.
function crypt(values, encrypt) {
  if (!Object.keys(values).length) return {}
  const script = [
    "$ErrorActionPreference='Stop'", 'Add-Type -AssemblyName System.Security',
    '$utf8=[Text.Encoding]::UTF8', '[Console]::InputEncoding=$utf8',
    '$data=[Console]::In.ReadToEnd() | ConvertFrom-Json',
    'foreach($p in $data.PSObject.Properties){',
    encrypt
      ? '$p.Value=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect($utf8.GetBytes($p.Value),$null,"CurrentUser"))'
      : '$p.Value=$utf8.GetString([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($p.Value),$null,"CurrentUser"))',
    '}', '[Console]::OutputEncoding=$utf8', '$data | ConvertTo-Json -Compress'
  ].join('\n')
  try {
    const shell = path.join(process.env.SystemRoot, 'System32/WindowsPowerShell/v1.0/powershell.exe')
    return JSON.parse(execFileSync(shell, ['-NoProfile', '-NonInteractive', '-Command', script], {
      input: JSON.stringify(values), encoding: 'utf8', windowsHide: true, timeout: 10000, stdio: ['pipe', 'pipe', 'ignore']
    }))
  } catch { throw new Notice('Windows 无法处理密钥，请确认使用相同的 Windows 账户') }
}

function validate(env) {
  try { proactiveConfig(env) } catch (e) { throw new Notice(e.message) }
  try { emotionConfig(env) } catch (e) { throw new Notice(e.message) }
  function range(key, name, min, max, integer = true) {
    const n = Number(env[key])
    if (!Number.isFinite(n) || n < min || n > max || (integer && !Number.isInteger(n)))
      throw new Notice(name + '应在 ' + min + ' 到 ' + max + ' 之间')
  }
  range('RECENT_TURNS', '最近对话轮数', 1, 100)
  range('API_TIMEOUT_SECONDS', '请求超时秒数', 3, 300)
  range('SCREEN_INTERVAL_SECONDS', '观察间隔秒数', 3, 3600)
  range('TTS_RATE', '语速', .5, 2, false)
  range('TTS_PITCH', '音调', .5, 2, false)
  if (!['system', 'monika', 'api', 'off'].includes(env.TTS_PROVIDER) || !['api', 'local', 'off'].includes(env.STT_PROVIDER))
    throw new Notice('请选择有效的语音服务')
  if (!['false', 'true'].includes(env.PRIVATE_MODE)) throw new Notice('请选择有效的隐私模式')
  if (!['false', 'true'].includes(env.AUTO_TRANSLATE_JA)) throw new Notice('请选择有效的日文补译选项')
  if (env.PTT_KEY === env.STOP_KEY || ![env.PTT_KEY, env.STOP_KEY].every(k => /^F([1-9]|1\d|2[0-4])$/.test(k)))
    throw new Notice('请使用两个不同的快捷键，范围为 F1 至 F24')
  for (const s of services) {
    const value = env[s + '_BASE_URL']
    if (value && config({ [s + '_BASE_URL']: value, [s + '_API_KEY']: 'check', [s + '_MODEL']: 'check' })[s.toLowerCase()].issue)
      throw new Notice(s + ' 地址需为 HTTPS 或本机 HTTP，不可包含密钥、参数或片段')
  }
}

class Settings {
  constructor(dir, base) {
    this.file = path.join(dir, 'settings.json')
    this.base = { ...defaults, ...base }
    this.env = { ...this.base }
    this.keys = {}
    this.overrides = {}
    if (!fs.existsSync(this.file)) return
    try {
      const { values, keys } = JSON.parse(fs.readFileSync(this.file, 'utf8'))
      for (const field of Object.keys(values)) {
        if (!Object.hasOwn(defaults, field) || typeof values[field] !== 'string') throw Error()
      }
      const merged = { ...this.base, ...values }
      const saved = crypt(keys, false)
      for (const s of services) {
        const target = merged[s + '_BASE_URL']
        const key = s + '_API_KEY'
        if (saved[s]) {
          const item = JSON.parse(saved[s])
          merged[key] = item.target === target ? item.key : ''
        } else if (target !== this.base[s + '_BASE_URL']) merged[key] = ''
      }
      this.overrides = values
      this.keys = keys
      this.env = merged
    } catch {
      this.error = '无法读取已保存的设置，原文件已保留。请检查 data/settings.json。当前仅启用无痕本地对话。'
      this.env = { ...defaults, PRIVATE_MODE: 'true', STT_PROVIDER: 'off' }
    }
  }
  form() {
    const fields = Object.fromEntries(Object.keys(defaults).map(k => [k, this.env[k]]))
    for (const s of services) fields[s + '_HAS_KEY'] = this.env[s + '_API_KEY'] ? 'true' : 'false'
    return fields
  }
  save(patch) {
    if (this.error) throw new Notice(this.error)
    const next = { ...this.env }, overrides = { ...this.overrides }, newKeys = {}
    for (const k of Object.keys(defaults)) {
      if (!Object.hasOwn(patch, k)) continue
      if (typeof patch[k] !== 'string' || patch[k].length > 2048) throw new Notice('设置值无效')
      const v = patch[k].trim()
      next[k] = v
      if (v === this.base[k]) delete overrides[k]
      else overrides[k] = v
    }
    validate(next)
    for (const s of services) {
      const target = next[s + '_BASE_URL']
      const key = s + '_API_KEY'
      const replacement = patch[key]?.trim()
      const clear = patch[s + '_CLEAR'] === 'true'
      if (clear && replacement) throw new Notice(s + ' 密钥不能同时清除和替换')
      if (clear || replacement) {
        next[key] = replacement || ''
        newKeys[s] = JSON.stringify({ target, key: next[key] })
        overrides[s + '_BASE_URL'] = target
      } else if (target !== this.env[s + '_BASE_URL'] && this.env[key]) {
        throw new Notice('修改 ' + s + ' 地址时，请重新填写或清除该服务的密钥')
      }
    }
    const keys = { ...this.keys, ...crypt(newKeys, true) }
    try {
      fs.mkdirSync(path.dirname(this.file), { recursive: true })
      fs.writeFileSync(this.file + '.tmp', JSON.stringify({ values: overrides, keys }, null, 2), { mode: 0o600 })
      fs.renameSync(this.file + '.tmp', this.file)
    } catch { throw new Notice('无法保存本地设置，请检查目录权限') }
    this.keys = keys
    this.overrides = overrides
    this.env = next
  }
}
module.exports = { Settings }
