'use strict'
const { execFile } = require('node:child_process')
const fs = require('node:fs')
const path = require('node:path')
const { Notice, request } = require('./api.cjs')
const { japanese } = require('./privacy.cjs')
const local = require('./japanese.cjs')
const win = path.resolve(__dirname, '../bin/monika-win.exe')

function run(file, args, input, timeout, signal) {
  return new Promise((resolve, reject) => {
    const job = execFile(file, args, {
      timeout, signal, windowsHide: true, maxBuffer: 32 * 1024 * 1024, encoding: 'buffer'
    }, (err, out) => err ? reject(err) : resolve(out))
    job.stdin.on('error', () => {}).end(input)
  })
}

async function transcribe(cfg, buffer, warn, signal) {
  signal?.throwIfAborted()
  const api = cfg.stt
  if (api.provider === 'off') throw new Notice('语音输入已关闭')
  if (!(buffer instanceof Uint8Array) || !buffer.length || buffer.length > 8 * 1024 * 1024)
    throw new Notice('录音为空或过长，请重试')
  if (api.provider === 'api') {
    try {
      const form = new FormData()
      form.set('file', new Blob([buffer], { type: 'audio/wav' }), 'voice.wav')
      form.set('model', api.model)
      form.set('language', api.language)
      const data = await request(api, '/audio/transcriptions', form, cfg.timeout, res => res.json(), signal)
      if (typeof data.text !== 'string' || !data.text.trim()) throw new Notice('没听清，请再说一遍')
      return data.text.trim()
    } catch (e) {
      if (signal?.aborted || !api.dir) throw e
      warn(e)
    }
  }
  if (!api.dir || !fs.existsSync(path.join(api.dir, 'model.bin')))
    throw new Notice('请将 WHISPER_MODEL_DIR 指向本地 faster-whisper 模型目录')
  let result
  try {
    result = await run(api.python, [path.join(__dirname, 'whisper.py'), api.dir, api.language],
      buffer, Math.max(120000, cfg.timeout), signal)
  } catch { throw new Notice('本地识别失败，请检查 Python、faster-whisper 和模型文件') }
  const text = result.toString('utf8').trim()
  if (!text) throw new Notice('没听清，请再说一遍')
  return text
}

function prosody(api, reply) {
  const [speed, tone] = ({
    happy: [0.1, 0.09], shy: [-0.08, 0.07], sad: [-0.18, -0.08],
    worried: [-0.14, -0.03], surprised: [0.12, 0.13], thinking: [-0.09, -0.04]
  })[reply.emotion] || [0, 0]
  const clamp = x => Math.min(2, Math.max(0.5, x))
  const pitch = clamp(api.pitch * (1 + tone * reply.intensity))
  return { pitch, speed: clamp(api.rate * (1 + speed * reply.intensity) / pitch) }
}

async function synthesize(cfg, reply, signal, onPart) {
  const api = cfg.tts
  if (api.provider === 'monika') {
    const text = japanese(reply.speech_ja, cfg)
    if (!text || reply.speech?.includes('［隐私］')) throw new Notice('没有可安全朗读的日文，已保留中文')
    const voice = local.style(cfg, reply)
    const parts = onPart ? [...local.readings(text)] : [text]
    for (const [index, part] of parts.entries()) {
      signal?.throwIfAborted()
      const wav = checkedWav(await local.render(part, voice, signal), 1)
      signal?.throwIfAborted()
      if (index === parts.length - 1) return wav
      onPart(wav)
    }
  }
  const { pitch, speed } = prosody(api, cfg.emotion?.voice === false ? { intensity: 0 } : reply)
  let bytes
  if (api.provider === 'api') {
    bytes = await request(api, '/audio/speech', {
      input: reply.speech, voice: api.voice, speed, response_format: 'wav'
    }, cfg.timeout, async res => new Uint8Array(await res.arrayBuffer()), signal)
  } else if (api.provider === 'system') {
    try {
      const script = fs.readFileSync(path.join(__dirname, 'speak.ps1'), 'utf8')
      const args = ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command', script]
      const data = { text: reply.speech, voice: api.voice, rate: Math.round(6 * Math.log2(speed)) }
      const shell = path.join(process.env.SystemRoot, 'System32/WindowsPowerShell/v1.0/powershell.exe')
      bytes = await run(shell, args, JSON.stringify(data), cfg.timeout, signal)
    } catch (error) {
      throw new Notice(error.code === 4 ? '找不到指定音色，请检查 TTS_VOICE 或安装中文语音' :
        '本机朗读失败，请检查 Windows 中文语音包或改用 TTS_PROVIDER=api')
    }
  }
  return checkedWav(bytes, pitch)
}

function checkedWav(bytes, pitch) {
  if (!bytes?.length) throw new Notice('没有收到语音数据')
  const wav = Buffer.from(bytes)
  if (wav.length < 44 || wav.toString('ascii', 0, 4) !== 'RIFF' || wav.toString('ascii', 8, 16) !== 'WAVEfmt ' ||
      wav.readUInt16LE(20) !== 1 || !wav.readUInt32LE(24) || !wav.readUInt16LE(32))
    throw new Notice('朗读接口需要返回 PCM WAV 音频')
  // Adjust playback pitch in memory. The requested speed compensates for the duration change.
  const sampleRate = Math.round(wav.readUInt32LE(24) * pitch)
  wav.writeUInt32LE(sampleRate, 24)
  wav.writeUInt32LE(sampleRate * wav.readUInt16LE(32), 28)
  return wav
}
module.exports = { transcribe, prosody, synthesize, win, run }
