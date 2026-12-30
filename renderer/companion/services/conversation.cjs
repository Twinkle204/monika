'use strict'
const { Notice } = require('./api.cjs')
const { chat, asksScreen, offline, unseen, unavailable, canTranslate, translate } = require('./dialogue.cjs')
const { respond } = require('./emotion.cjs')
const { synthesize, transcribe } = require('./voice.cjs')
const localVoice = require('./japanese.cjs')
const { redact, japanese } = require('./privacy.cjs')

class Conversation {
  constructor(send, warn) {
    this.send = send
    this.warn = warn
    this.muted = false
  }
  silence() {
    this.speaking?.abort()
    this.speaking = null
  }
  stop() {
    this.active?.abort()
    this.active = null
    this.silence()
  }
  async speak(cfg, reply, id, event = 'audio') {
    if (this.muted || cfg.tts.provider === 'off') return
    const job = this.speaking = new AbortController()
    job.preview = event === 'previewAudio'
    job.reminder = event === 'assistantAudio'
    const play = wav => {
      if (!job.signal.aborted) this.send(event, wav.toString('base64'), id)
    }
    try {
      play(await synthesize(cfg, reply, job.signal, job.preview ? undefined : play))
    } catch (e) {
      if (!job.signal.aborted) this.warn('朗读', e, id)
    } finally { if (this.speaking === job) this.speaking = null }
  }
  async run({ action, value, id }, cfg, memory, watcher, greeting = '') {
    this.stop()
    const job = this.active = new AbortController()
    const { signal } = job
    const emit = (name, data) => { if (!signal.aborted) this.send(name, data, id) }
    const warn = (area, e) => { if (!signal.aborted) this.warn(area, e, id) }
    try {
      if (watcher.once && !watcher.current()) throw new Notice('正在查看屏幕，请稍等')
      const scene = watcher.once ? watcher.take(true) : null
      const input = action === 'send' ? value :
        await transcribe(cfg, Buffer.from(value, 'base64'), e => warn('识别转本地', e), signal)
      if (signal.aborted) return
      // Separate an ISO date from its hour before the phone-number filter runs.
      const text = redact(input.trim().replace(/(\d{4})-(\d{2})-(\d{2})\s+(?=\d{1,2}[:：]\d{2}\s*提醒我)/g, '$1年$2月$3日'), cfg)
      if (!text || text.length > 8000) throw new Notice('请发送 1 到 8000 字的消息')
      const local = this.assistant?.(text)
      if (local) {
        emit('question', text)
        emit('reply', local)
        return
      }
      const screenQuestion = asksScreen(text)
      const context = scene || (screenQuestion && !watcher.once ? watcher.take(true) : null)
      emit('question', text)
      let reply, failed = false
      try {
        reply = await chat(cfg, memory, text, context, s => emit('partial', redact(s, cfg)), signal, greeting)
      } catch (e) {
        if (signal.aborted) return
        warn('对话', e)
        failed = true
        reply = offline(text, cfg.private ? '' : memory.name(cfg.name), context, cfg.private ? null : memory)
      }
      if (signal.aborted) return
      reply.speech = redact(reply.speech, cfg)
      if (reply.speech_ja) {
        reply.speech_ja = reply.speech.includes('［隐私］') || text.includes('［隐私］') ? '' : japanese(reply.speech_ja, cfg)
      }
      const excluded = reply.localOnly || !!context || screenQuestion || reply.look_at_screen || reply.speech === unseen
      const valid = !cfg.private && !excluded && !failed && reply.speech !== unavailable &&
        !text.includes('［隐私］') && !reply.speech.includes('［隐私］')
      if (!reply.speech_ja && !failed && !cfg.llm.issue && !excluded) {
        if (valid && !watcher.enabled && canTranslate(cfg, text, reply)) {
          emit('translating', reply.speech)
          try { reply.speech_ja = await translate(cfg, reply.speech, signal) }
          catch (e) { warn('日语补译', e) }
          if (signal.aborted) return
        } else {
          emit('notice', !valid || reply.jaBlocked || watcher.enabled
            ? '日语 · 本轮受隐私保护，已跳过日文补译'
            : '日语 · 模型未提供可用的日文，本轮只显示中文')
        }
      }
      if (valid) Object.assign(reply, respond(memory.feeling, text, reply, cfg.emotion.seconds))
      try {
        const changed = memory.remember(text, reply.speech, excluded, valid ? reply : null, reply.speech_ja)
        if (changed) emit('memory', memory.data.entries)
      }
      catch (error) { warn('记忆', error) }
      emit('reply', { ...reply, stage: memory.relationship.stage })
      if ((!reply.localOnly || cfg.tts.provider !== 'api') && (cfg.tts.provider !== 'monika' || reply.speech_ja))
        this.speak(cfg, reply, id)
    } catch (e) { warn(action === 'send' ? '对话' : '语音识别', e) }
    finally {
      if (this.active === job) {
        this.active = null
        const waiting = this.speaking && cfg.tts.provider === 'monika'
        emit('idle', waiting ? (localVoice.ready() ? 'synthesizing' : 'loading') : true)
      }
    }
  }
}
module.exports = { Conversation }
