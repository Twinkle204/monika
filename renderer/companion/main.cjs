'use strict'
const fs = require('node:fs')
const path = require('node:path')
const readline = require('node:readline')
const { spawn } = require('node:child_process')
const { config, root } = require('./services/config.cjs')
const { Notice, report } = require('./services/api.cjs')
const { Memory } = require('./services/memory.cjs')
const { chat, asksScreen, offline } = require('./services/dialogue.cjs')
const { synthesize, transcribe } = require('./services/voice.cjs')
const { Watcher } = require('./services/screen.cjs')
const { loadModel } = require('./services/model.cjs')

const smoke = process.argv.includes('--smoke')
const cfg = config(smoke ? {} : undefined)
const dir = path.join(root, smoke ? '.tmp/verification/test-data' : 'data')
const memory = new Memory(dir, cfg.turns)
if (smoke) memory.save('', [])
const desktop = spawn(path.join(__dirname, 'bin/Monika.exe'), smoke ? ['--smoke'] : [],
  { stdio: ['pipe', 'pipe', 'inherit'] })
desktop.on('error', e => { report('桌面启动', e); process.exit(1) })
desktop.stdin.on('error', () => {})
if (memory.readonly) cfg.notices.unshift('记忆文件异常，已保护原文件，请检查 data/memory.json')
let speaking, busy = false, muted = cfg.tts.provider === 'off'
function send(event, value) {
  desktop.stdin.write(JSON.stringify({ event, value }) + '\n')
}
function warn(area, error) {
  send('notice', report(area, error))
}
const watcher = new Watcher(cfg, error => {
  send('watch', { enabled: watcher.enabled, error: error ? report('看屏幕', error) : '' })
})

function stop() {
  speaking?.abort()
  speaking = null
}
async function speak(reply) {
  if (muted) return
  const job = speaking = new AbortController()
  try {
    const wav = await synthesize(cfg, reply, job.signal)
    if (!job.signal.aborted) send('audio', wav.toString('base64'))
  } catch (e) {
    if (!job.signal.aborted) warn('朗读', e)
  } finally { if (speaking === job) speaking = null }
}

async function ask(text) {
  text = text.trim()
  if (!text || text.length > 8000) throw new Notice('请发送 1 到 8000 字的消息')
  const scene = watcher.current()
  send('question', text)
  let reply
  try {
    reply = await chat(cfg, memory, text, scene, partial => send('partial', partial))
  } catch (e) {
    warn('对话', e)
    reply = offline(text, memory.name(cfg.name), scene, memory.data.summary)
  }
  try { memory.remember(text, reply.speech, asksScreen(text) || reply.look_at_screen) }
  catch (error) { warn('记忆', error) }
  send('reply', reply)
  send('memory', memory.data.summary)
  speak(reply)
}

async function dispatch({ action, value }) {
  switch (action) {
    case 'ready': return watcher.set(cfg.enabled)
    case 'stop': return stop()
    case 'mute':
      stop()
      muted = !!value || cfg.tts.provider === 'off'
      return
    case 'watch': return watcher.set(!!value)
    case 'clear':
    case 'save':
      if (busy) throw new Notice('当前对话结束后再修改记忆')
      if (action === 'clear') { memory.save('', []); stop() }
      else memory.save(value)
      send(action, memory.data.summary)
      return
    case 'send':
    case 'recording':
      if (busy) throw new Notice('请等当前回复结束')
      busy = true
      stop()
      try {
        const text = action === 'send' ? value :
          await transcribe(cfg, Buffer.from(value, 'base64'), err => warn('识别转本地', err))
        await ask(text)
      } catch (e) { warn(action === 'send' ? '对话' : '语音识别', e) }
      finally { busy = false; send('idle', true) }
  }
}

// Only the parent/child pipes carry messages. No web server or listening port.
const input = readline.createInterface({ input: desktop.stdout })
input.on('line', line => {
  if (!line.startsWith('{')) return
  try { dispatch(JSON.parse(line)).catch(e => warn('操作', e)) }
  catch { warn('操作', new Notice('无法读取界面消息')) }
})
desktop.on('close', code => {
  stop()
  watcher.set(false)
  if (smoke) {
    const result = path.join(root, '.tmp/verification/result.txt')
    if (fs.existsSync(result)) console.log(fs.readFileSync(result, 'utf8'))
  }
  process.exit(code ?? 1)
})
send('init', {
  ...memory.data, name: memory.name(cfg.name), notices: cfg.notices, local: !!cfg.llm.issue,
  ptt: cfg.ptt, stop: cfg.stop, muted, ttsOff: cfg.tts.provider === 'off',
  micIssue: cfg.stt.provider === 'off' ? '语音输入已关闭' :
    cfg.stt.provider === 'local' && !cfg.stt.dir ? '本地识别需要 WHISPER_MODEL_DIR' :
    cfg.stt.provider === 'api' && !cfg.stt.dir ? cfg.stt.issue : ''
})
loadModel().then(model => { if (model) send('model', model) }).catch(error => {
  report('Live2D', error)
  send('model', null)
})
