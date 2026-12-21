'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const os = require('node:os')
const { setImmediate } = require('node:timers/promises')
const { config } = require('../services/config.cjs')
const { Settings } = require('../services/settings.cjs')
const { messages, asksScreen, testConnection } = require('../services/dialogue.cjs')
const { redact } = require('../services/privacy.cjs')
const { Memory } = require('../services/memory.cjs')
const { Watcher } = require('../services/screen.cjs')
const { Conversation } = require('../services/conversation.cjs')

function directory(t) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-test-'))
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }))
  return dir
}
const api = { LLM_BASE_URL: 'https://example.com/v1', LLM_MODEL: 'mock', LLM_API_KEY: 'mock-access-key' }

test('连接测试只发送固定提示，缺少配置时不发请求', async t => {
  const calls = []
  t.mock.method(globalThis,'fetch', async (_, init) => {
    calls.push(JSON.parse(init.body))
    return Response.json({ choices: [{ message: { content: 'OK' } }] })
  })
  await assert.rejects(testConnection(config({})), /LLM/)
  await testConnection(config({ ...api, USER_NAME: '个人信息' }))
  assert.deepEqual(calls, [{ messages: [{ role: 'user', content: '只回复 OK' }], stream: true, model: 'mock' }])
})

test('保留日期，避免把与屏幕无关的闲聊当作观察请求', () => {
  assert.equal(redact('上次话题：2026-12-17 今天好累'),'上次话题：2026-12-17 今天好累')
  assert.equal(redact('电话 13812345678'),'［隐私］')
  assert.equal(asksScreen('我在桌面上放了个小猫摆件'),false)
  assert.equal(asksScreen('电脑屏幕是什么'),false)
  assert.equal(asksScreen('能帮我看看屏幕上的报错吗'),true)
})

test('设置只保留变更，保留原配置，不向界面回传密钥或在重启时看屏幕', t => {
  const dir = directory(t)
  const settings = new Settings(dir, { ...api, SCREEN_ENABLED: 'true' })
  assert.equal(config(settings.env).enabled, false)
  assert.equal(settings.form().LLM_HAS_KEY, 'true')
  assert.ok(!JSON.stringify(settings.form()).includes(api.LLM_API_KEY))
  settings.save({ USER_NAME: '小林', PRIVATE_MODE: 'true', RECENT_TURNS: '20', PTT_KEY: 'F3' })
  assert.ok(!fs.readFileSync(settings.file, 'utf8').includes(api.LLM_API_KEY))
  const reload = new Settings(dir, { ...api, LLM_MODEL: 'new-model' })
  assert.equal(reload.env.LLM_MODEL, 'new-model')
  assert.equal(reload.env.LLM_API_KEY, api.LLM_API_KEY)
  assert.equal(reload.env.PTT_KEY, 'F3')
  assert.equal(config(reload.env).private, true)
  for (const bad of [{ LLM_BASE_URL: 'https://other.example' }, { PTT_KEY: 'F9' },
    { VISION_BASE_URL: 'http://example.com' }, { TTS_RATE: '4' }, { SCREEN_INTERVAL_SECONDS: '0' }])
    assert.throws(() => reload.save(bad))
  assert.equal(new Settings(dir, api).env.PTT_KEY, 'F3')
  fs.writeFileSync(settings.file, '{')
  const broken = new Settings(dir, api)
  assert.equal(config(broken.env).private, true)
  assert.ok(config(broken.env).llm.issue)
  assert.throws(() => broken.save({}))
  assert.equal(fs.readFileSync(settings.file, 'utf8'), '{')
})

test('迁移内容、手动记忆和当前输入都过滤敏感信息，无痕不读写数据库', t => {
  const dir = directory(t), cfg = config(api)
  const file = path.join(dir, 'memory.json')
  const sample = '验证码 123456\nme@example.com\n' + api.LLM_API_KEY
  const sensitive = /123456|me@example\.com|mock-access-key/
  fs.writeFileSync(file, JSON.stringify({ summary: sample, history: [{ user: sample, speech: sample }] }))
  const m = new Memory(dir, 10, cfg)
  assert.doesNotMatch(JSON.stringify(m.data), sensitive)
  m.remember(sample, sample, false)
  assert.throws(() => m.manage('save', { kind: 'profile', text: api.LLM_API_KEY }), /敏感/)
  m.manage('save', { kind: 'profile', text: '普通消息' })
  const before = fs.readFileSync(m.file)
  assert.doesNotMatch(before.toString(), sensitive)
  assert.doesNotMatch(JSON.stringify(messages(m, cfg, sample)), sensitive)
  const privacy = config({ ...api, PRIVATE_MODE: 'true' })
  const hidden = new Memory(dir, 10, privacy)
  assert.deepEqual(hidden.data, { entries: [], history: [] })
  assert.doesNotMatch(JSON.stringify(messages(m, privacy, '你好')), /普通消息/)
  hidden.remember('临时内容', '回答', false)
  assert.throws(() => hidden.manage('clear'))
  m.remember('看屏幕', '屏幕上的内容', true)
  assert.deepEqual(fs.readFileSync(m.file), before)
})

function fixture(t, options = {}) {
  const cfg = config({ ...api, TTS_PROVIDER: 'off', ...options })
  const memory = new Memory(directory(t), 10, cfg)
  const watcher = new Watcher(cfg, () => {})
  const events = []
  const turn = new Conversation((kind, value, id) => events.push({ kind, value, id }),
    (area, e) => assert.fail(area + ' ' + e.message))
  t.after(() => { turn.stop(); watcher.set(false) })
  return { memory, watcher, events, turn, run: (value, id = 1, action = 'send') =>
    turn.run({ action, value, id }, cfg, memory, watcher) }
}
const result = speech => Response.json({ choices: [{ message: { content: JSON.stringify({speech,speech_ja:'はい。'}) } }] })

test('打断生成后立即允许下一轮。即使旧请求忽略取消并迟到，也不保存、不朗读、不重置新状态', async t => {
  const { run, events, memory, turn } = fixture(t)
  let resolve, signal
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    if (signal) return result('新回复')
    signal = init.signal
    return new Promise(r => { resolve = r })
  })
  const old = run('上一条')
  turn.stop()
  assert.equal(signal.aborted, true)
  await run('下一条', 2)
  resolve(result('旧回复'))
  await old
  assert.deepEqual(events.filter(e => e.id === 1).map(e => e.kind), ['question'])
  assert.deepEqual(events.filter(e => e.kind === 'idle').map(e => e.id), [2])
  assert.deepEqual(memory.data.history, [{ user: '下一条', speech: '新回复', speech_ja:'はい。', local: false }])
})

test('打断录音识别后不回退、不提问，打断语音合成后不再发送音频', async t => {
  const { run, events, turn } = fixture(t, {
    STT_BASE_URL: api.LLM_BASE_URL, STT_MODEL: 'stt', STT_API_KEY: 'example', WHISPER_MODEL_DIR: 'fake',
    TTS_BASE_URL: api.LLM_BASE_URL, TTS_MODEL: 'tts', TTS_API_KEY: 'example', TTS_VOICE: 'fake', TTS_PROVIDER: 'api'
  })
  const signals = []
  t.mock.method(globalThis, 'fetch', async (url, init) => {
    if (url.endsWith('completions')) return result('回复')
    signals.push(init.signal)
    return new Promise((_, reject) => init.signal.addEventListener('abort', () => reject(Error('cancel'))))
  })
  const rec = run('YWJj', 1, 'recording')
  turn.stop()
  await rec
  assert.equal(events.length, 0)
  await run('新对话', 2)
  assert.equal(signals.length, 2)
  turn.stop()
  await setImmediate()
  assert.ok(signals.every(s => s.aborted))
  assert.equal(events.some(e => e.kind === 'audio'), false)
})

test('单次仅供下一条消息，连续只随画面问题发送，屏幕信息不写入历史', async t => {
  const { run, watcher, memory } = fixture(t, {
    VISION_BASE_URL: api.LLM_BASE_URL, VISION_MODEL: 'vision', VISION_API_KEY: 'example'
  })
  const calls = []
  watcher.grab = async () => Buffer.of(1)
  watcher.vision = async () => ({ scene: '画面标记' })
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    calls.push(init.body.includes('画面标记'))
    return result('回答')
  })
  watcher.set(true, true)
  await setImmediate()
  await run('这道题怎么解')
  assert.equal(watcher.enabled, false)
  await run('你好')
  watcher.set(true)
  await setImmediate()
  await run('今天好累')
  await run('看看屏幕')
  assert.deepEqual(calls, [true, false, false, true])
  assert.deepEqual(memory.data.history.map(h => h.user), ['你好', '今天好累'])
  watcher.set(true, true)
  await setImmediate()
  watcher.timestamp -= 31000
  assert.equal(watcher.current(), null)
  watcher.set(false)
})
