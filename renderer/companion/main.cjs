'use strict'
const fs = require('node:fs')
const path = require('node:path')
const readline = require('node:readline')
const { parseEnv } = require('node:util')
const { spawn } = require('node:child_process')
const { config, root } = require('./services/config.cjs')
const { Settings } = require('./services/settings.cjs')
const { Notice, report } = require('./services/api.cjs')
const { Memory, protectedFile } = require('./services/memory.cjs')
const { Conversation } = require('./services/conversation.cjs')
const japanese = require('./services/japanese.cjs')
const { Initiative, quiet } = require('./services/initiative.cjs')
const { Assistant, failed } = require('./services/assistant.cjs')
const { testConnection } = require('./services/dialogue.cjs')
const { Watcher } = require('./services/screen.cjs')
const { loadModel } = require('./services/model.cjs')
const { loadPro } = require('./services/pro.cjs')

const smoke = process.argv.includes('--smoke')
const dir = path.join(root, smoke ? '.tmp/verification/test-data/' + process.pid + '-' + Date.now() : 'data')
let base = {}
if (!smoke) {
  try { base = parseEnv(fs.readFileSync(path.join(root, '.env'), 'utf8')) }
  catch { /* All external services are optional. */ }
}
const settings = new Settings(dir, base)
const desktopArgs = smoke ? ['--smoke'] : process.argv.includes('--preview') ? ['--preview'] : []
const desktop = spawn(path.join(__dirname, 'bin/Monika.exe'), desktopArgs,
  { stdio: ['pipe', 'pipe', 'inherit'] })
desktop.on('error', e => { report('桌面启动', e); process.exit(1) })
desktop.stdin.on('error', () => {})
function send(event, value, id) {
  desktop.stdin.write(JSON.stringify({ event, value, id }) + '\n')
}
function warn(area, error, id) {
  send('notice', report(area, error), id)
}
const conversation = new Conversation(send, warn)
const assistant = new Assistant(dir)
let blocked = false, lastTurn = -1
function publishAssistant(feedback = '', error = '') {
  if (assistant.focused) company.reset(false)
  try {
    send('assistant', { ...assistant.view(), feedback, failure:error })
  } catch (e) {
    send('assistant', { error:failed(e), items:[], week:[] })
  }
}
conversation.assistant = text => {
  const result = assistant.handle(text)
  if (result) publishAssistant()
  return result
}
let cfg, memory, watcher, probe, company
function cancelTest() {
  if (!probe) return
  probe.abort()
  probe = null
  send('tested', '已取消连接测试')
}
function configure(initial) {
  company?.reset()
  cfg = config(settings.env)
  if (cfg.tts.provider !== 'monika') japanese.close()
  if (cfg.private) cfg.name = ''
  memory = new Memory(dir, cfg.turns, cfg)
  company = new Initiative(dir, cfg, memory, send)
  if (settings.error) cfg.notices.unshift(settings.error)
  if (memory.readonly) cfg.notices.unshift(protectedFile)
  watcher = new Watcher(cfg, error => {
    send('watch', {
      enabled: watcher.enabled, once: watcher.once, prepared: !!watcher.current(),
      error: error ? report('看屏幕', error) : ''
    })
  })
  send(initial ? 'init' : 'configured', {
    ...memory.data, relationship: memory.relationship, name: memory.name(cfg.name), notices: cfg.notices, local: !!cfg.llm.issue,
    memoryError: memory.readonly ? protectedFile : '', legacy: !!memory.legacy,
    fields: settings.form(), private: cfg.private, interval: cfg.interval / 1000,
    ptt: cfg.ptt, stop: cfg.stop, ttsOff: cfg.tts.provider === 'off',
    micIssue: cfg.stt.provider === 'off' ? '语音输入已关闭' :
      cfg.stt.provider === 'local' && !cfg.stt.dir ? '本地识别需要 WHISPER_MODEL_DIR' :
      cfg.stt.provider === 'api' && !cfg.stt.dir ? cfg.stt.issue : ''
  })
  company.publish()
  assistant.configure(cfg)
  publishAssistant()
}

const selection = path.join(dir, 'model.txt')
let rig
async function dispatch(message) {
  const { action, value } = message
  switch (action) {
    case 'assistant': {
      try {
        const result = assistant.action(value)
        publishAssistant(result.speech)
      } catch (e) { publishAssistant('', failed(e)) }
      return
    }
    case 'availability':
      blocked = value !== 'ready'
      if (blocked && conversation.speaking?.reminder) conversation.silence()
      if (value === 'sleep' && assistant.running) assistant.action({ op:'pause' })
      return publishAssistant()
    case 'silenceReminder':
      if (conversation.speaking?.reminder) conversation.silence()
      return
    case 'readReminder':
      if (blocked || cfg.private || company.record.paused || quiet(cfg.proactive,new Date()) ||
          assistant.focused || conversation.active || conversation.speaking || company.job || probe ||
          !['monika','system'].includes(cfg.tts.provider)) return
      return conversation.speak(cfg, { speech:'约好的时间到了。', speech_ja:'あの、そろそろお時間です。',
        emotion:'happy', intensity:.45 }, message.id, 'assistantAudio')
    case 'switchModel':
      return openModel(value === 'classic')
    case 'rememberModel':
      fs.writeFileSync(selection, value === 'classic' ? 'classic' : 'pro')
      return
    case 'pose':
      try {
        const frame = rig.update(value)
        // Large Pro frames contain only base64; skip the JSON round trip.
        if (rig.model) desktop.stdin.write('@' + frame + '\n')
        else send('geometry', frame)
      } catch {
        rig?.close()
        rig = null
        send('geometry', null)
      }
      return
    case 'pulse':
      if (smoke) company.due = 0
      return company.tick(value === true && !assistant.focused && !conversation.active && !conversation.speaking && !watcher.enabled && !probe,
        conversation.muted, message.id)
    case 'pauseCompany': return company.pause(value === true)
    case 'holdCompany':
      company.reset(false)
      return company.publish()
    case 'stop':
      company.reset()
      company.publish()
      cancelTest()
      conversation.stop()
      watcher.set(false)
      return
    case 'silence':
      company.reset(false)
      return conversation.silence()
    case 'cancelTest':
      if (conversation.speaking?.preview) conversation.silence()
      if (cfg.tts.provider !== 'monika') japanese.close()
      return cancelTest()
    case 'testConnection': {
      if (probe) return
      const attempt = probe = new AbortController()
      try {
        await testConnection(cfg, attempt.signal)
        if (!attempt.signal.aborted) send('tested', '')
      } catch (error) {
        if (!attempt.signal.aborted) send('tested', report('测试连接', error))
      } finally { if (probe === attempt) probe = null }
      return
    }
    case 'mute':
      conversation.muted = !!value
      if (value) { conversation.silence(); company.reset(false); japanese.close() }
      else if (cfg.tts.provider === 'monika') japanese.warm()
      return
    case 'previewVoice': {
      if (conversation.muted || conversation.active || !['daily','bright'].includes(value)) return
      company.reset(false)
      conversation.silence()
      const preview = { ...cfg, tts: { provider: 'monika' }, emotion: { voice: true } }
      return conversation.speak(preview, { speech: '欢迎回来。今天过得怎么样？', speech_ja: 'おかえりなさい。今日はどうでしたか？',
        emotion: value === 'bright' ? 'happy' : 'neutral', intensity: .8 }, message.id, 'previewAudio')
    }
    case 'watch':
      company.reset()
      return watcher.set(value === true || value === 'once', value === 'once')
    case 'configure':
      if (conversation.active) return send('settingsError','请先打断或等待回复结束再应用设置')
      cancelTest()
      watcher.set(false)
      try { settings.save(value) }
      catch (error) { return send('settingsError', report('设置', error)) }
      conversation.silence()
      configure(false)
      return
    case 'clear':
    case 'resetBond':
    case 'clearHistory':
    case 'remove':
    case 'save':
      if (conversation.active) throw new Notice('当前对话结束后再修改记忆')
      memory.manage(action, value)
      company.reset()
      conversation.stop()
      send('managed', { action, ...memory.data, relationship: memory.relationship, name: memory.name(cfg.name),
        resetChat: action !== 'resetBond' && (action !== 'save' || !!value.id) })
      return
    case 'send':
    case 'recording': {
      if (message.id <= lastTurn) return
      lastTurn = message.id
      const greeting = company.take()
      company.publish()
      return conversation.run(message, cfg, memory, watcher, greeting)
    }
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
  assistant.close()
  rig?.close()
  company?.reset()
  probe?.abort()
  conversation.stop()
  japanese.close()
  watcher.set(false)
  if (smoke) {
    const result = path.join(root, '.tmp/verification/result.txt')
    if (fs.existsSync(result)) console.log(fs.readFileSync(result, 'utf8'))
  }
  process.exit(code ?? 1)
})
async function openModel(classic) {
  const assets = path.join(root, 'assets')
  rig?.close()
  rig = null
  const proInstalled = fs.existsSync(path.join(assets, 'models/MonicaPro/MonicaPro_transbrow.model3.json'))
  if (!classic && proInstalled) {
    try {
      rig = await loadPro(assets)
      send('model', rig.model)
      return
    } catch (error) {
      report('Monica Pro', error)
      send('notice', 'Pro 模型加载失败，正在切回原版')
    }
  }
  try {
    const model = await loadModel(assets, native => { rig = native })
    if (model) send('model', rig ? { ...model, meshes: rig.meshes, rest: rig.rest } : model)
    else if (classic || proInstalled) send('model', null)
  } catch (error) {
    report('Live2D', error)
    send('model', null)
  }
}
configure(true)
setInterval(() => {
  try { if (assistant.tick()) publishAssistant() }
  catch (e) { publishAssistant('',failed(e)) }
},1000).unref()
let preferred = process.argv.includes('--classic') ? 'classic' : process.env.MONIKA_PET_MODEL
if (!preferred && fs.existsSync(selection)) {
  try { preferred = fs.readFileSync(selection, 'utf8').trim() } catch { /* Use the installed model. */ }
}
openModel(preferred === 'classic' && fs.existsSync(path.join(root,'assets/models/Monica/Monica.model3.json')))
