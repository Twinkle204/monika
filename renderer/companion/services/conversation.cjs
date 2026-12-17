'use strict'
const { Notice } = require('./api.cjs')
const { chat, asksScreen, offline } = require('./dialogue.cjs')
const { synthesize, transcribe } = require('./voice.cjs')
const { redact } = require('./privacy.cjs')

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
  async speak(cfg, reply, id) {
    if (this.muted || cfg.tts.provider === 'off') return
    const job = this.speaking = new AbortController()
    try {
      const wav = await synthesize(cfg, reply, job.signal)
      if (!job.signal.aborted) this.send('audio', wav.toString('base64'), id)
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
      const text = redact(input.trim(), cfg)
      if (!text || text.length > 8000) throw new Notice('请发送 1 到 8000 字的消息')
      const screenQuestion = asksScreen(text)
      const context = scene || (screenQuestion && !watcher.once ? watcher.take(true) : null)
      emit('question', text)
      let reply
      try {
        reply = await chat(cfg, memory, text, context, s => emit('partial', redact(s, cfg)), signal, greeting)
      } catch (e) {
        if (signal.aborted) return
        warn('对话', e)
        reply = offline(text, cfg.private ? '' : memory.name(cfg.name), context, cfg.private ? null : memory)
      }
      if (signal.aborted) return
      reply.speech = redact(reply.speech, cfg)
      try {
        const changed = memory.remember(text, reply.speech, reply.localOnly || !!context || screenQuestion || reply.look_at_screen)
        if (changed) emit('memory', memory.data.entries)
      }
      catch (error) { warn('记忆', error) }
      emit('reply', reply)
      if (!reply.localOnly || cfg.tts.provider === 'system') this.speak(cfg, reply, id)
    } catch (e) { warn(action === 'send' ? '对话' : '语音识别', e) }
    finally {
      if (this.active === job) {
        this.active = null
        emit('idle', true)
      }
    }
  }
}
module.exports = { Conversation }
