'use strict'
const fs = require('node:fs')
const path = require('node:path')
const childProcess = require('node:child_process')
const { createInterface } = require('node:readline')
const { root } = require('./config.cjs')
const { Notice } = require('./api.cjs')

const dir = path.join(root, 'voice-local')
const python = path.join(dir, 'engine-env/Scripts/python.exe')
const script = path.join(__dirname, 'japanese.py')
let worker
const ready = () => !!worker?.ready

// Start with a natural pause. Leave short replies and the audition prompts intact.
function* readings(text) {
  let first = true
  while (text.length > (first ? 24 : 36)) {
    const breaks = [...text.slice(0, 36).matchAll(/(?:[。！？!?]+|…+|\.{3,})[」』）”]*|[、，,]/gu)]
      .map(m => m.index + m[0].length)
      .filter(at => at >= 9 && text.length - at >= 5)
    if (!breaks.length) break // The decoder also bounds unpunctuated input.
    const end = first ? breaks[0] : breaks.at(-1)
    yield text.slice(0, end)
    text = text.slice(end)
    first = false
  }
  yield text
}

function style(cfg, reply) {
  if (cfg.emotion?.voice === false) return 'daily'
  const joyful = reply.emotion === 'happy' && reply.intensity >= .5
  const excited = reply.emotion === 'surprised' && reply.intensity >= .65 &&
    /太好了|好棒|好厉害|好开心|成功了|好耶|やった|すごい|うれしい/.test((reply.speech || '') + (reply.speech_ja || ''))
  return joyful || excited ? 'bright' : 'daily'
}

function close(child = worker) {
  if (!child) return
  if (worker === child) worker = null
  child.finish?.(new Notice('本机日语合成中断，请检查语音环境和显存'))
  if (child.exitCode === null && !child.killed) child.kill()
}

function warm() {
  if (worker) return worker
  if (!fs.existsSync(python) || !fs.existsSync(path.join(dir, 'audition.py'))) return null
  const env = { PYTHONUTF8: '1', PYTHONDONTWRITEBYTECODE: '1', HF_HUB_OFFLINE: '1',
    NUMBA_CACHE_DIR: path.join(root, '.tmp/v06/numba') }
  for (const k of ['SystemRoot', 'PATH', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'ProgramData'])
    if (process.env[k]) env[k] = process.env[k]
  const child = worker = childProcess.spawn(python, ['-u', script], {
    cwd: dir, windowsHide: true, env, stdio: ['pipe', 'pipe', 'ignore']
  })
  child.on('error', () => close(child))
  child.stdin.on('error', () => close(child))
  child.once('close', () => close(child))
  child.sequence = 0
  createInterface({ input: child.stdout }).on('line', line => {
    if (line === 'ready') { child.ready = true; return }
    const prefix = child.sequence + ':'
    if (!child.finish || !line.startsWith(prefix)) return
    const data = line.slice(prefix.length)
    if (!data.startsWith('wav:')) return child.finish(new Notice('本句日语合成失败，已保留文字'))
    child.finish(null, Buffer.from(data.slice(4), 'base64'))
  })
  return child
}

// Keep the model loaded across interruptions. Only a matching sequence can resolve a turn.
function render(text, voice, signal) {
  return new Promise((resolve, reject) => {
    signal?.throwIfAborted()
    const child = warm()
    if (!child) throw new Notice('未找到本机日语语音环境，请检查 voice-local 或切换 Windows 语音')
    if (child.finish) throw new Notice('上一句仍在合成，请先打断')
    const id = ++child.sequence
    const abort = () => {
      child.stdin.write(JSON.stringify({ cancel: id }) + '\n')
      child.finish?.(signal.reason)
    }
    const timer = setTimeout(() => close(child), child.ready ? 45000 : 120000)
    child.finish = (err, bytes) => {
      clearTimeout(timer)
      signal?.removeEventListener('abort', abort)
      child.finish = null
      if (err) reject(err)
      else resolve(bytes)
    }
    signal?.addEventListener('abort', abort, { once: true })
    child.stdin.write(JSON.stringify({ id, text, voice }) + '\n')
  })
}
module.exports = { style, render, warm, close, ready, readings }
