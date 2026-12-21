'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const os = require('node:os')
const path = require('node:path')
const { DatabaseSync } = require('node:sqlite')
const { Memory } = require('../services/memory.cjs')
const { Conversation } = require('../services/conversation.cjs')
const { Initiative } = require('../services/initiative.cjs')
const { config } = require('../services/config.cjs')
const { Settings } = require('../services/settings.cjs')
const { messages } = require('../services/dialogue.cjs')
const { synthesize } = require('../services/voice.cjs')

const online = { LLM_BASE_URL:'https://example.com/v1', LLM_MODEL:'test', LLM_API_KEY:'mock-key' }
const answer = content => Response.json({ choices: [{ message: { content } }] })
function fixture(t, env = {}) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-emotion-'))
  t.after(() => fs.rmSync(dir, { recursive:true, force:true }))
  let time = new Date(2026,11,17,10).getTime()
  const now = () => time
  const load = options => new Memory(dir, 10, config({ TTS_PROVIDER:'off', ...env, ...options }), now)
  const memory = load()
  const replies = [], warnings = []
  const turn = new Conversation((event, value) => { if (event === 'reply') replies.push(value) },
    (area, e) => warnings.push(area + e.message))
  async function say(value, m = memory) {
    await turn.run({ action:'send', value }, m.cfg, m, { once:false, take:() => null })
    return replies.at(-1)
  }
  return { dir, memory, load, say, turn, now, warnings, replies, advance: seconds => { time += seconds * 1000 } }
}
function context(m, text, scene) {
  return JSON.parse(messages(m, m.cfg, text, scene)[0].content.split('\n参考数据 ')[1])
}

test('夸奖后简短回应保留害羞，逐轮变淡，安慰和正事立刻切换', async t => {
  const { say, memory, advance, load, warnings } = fixture(t)
  const first = await say('你今天真可爱')
  assert.equal(first.emotion, 'shy')
  advance(30)
  const second = await say('嗯，我在听', load())
  assert.equal(second.emotion, 'shy')
  assert.ok(second.intensity < first.intensity && second.intensity > 0)
  assert.match(second.speech, /刚才/)
  const restored = load()
  assert.equal(restored.feeling.intensity, second.intensity)
  const comfort = await say('今天面试没过，有点难过', restored)
  assert.equal(comfort.emotion, 'sad')
  assert.doesNotMatch(comfort.speech, /开心|不好意思/)
  assert.equal((await say('嗯', restored)).emotion, 'sad')
  assert.equal((await say('好多了', restored)).emotion, 'neutral')
  assert.equal((await say('好累', restored)).emotion, 'worried')
  assert.equal((await say('我不累了', restored)).emotion, 'neutral')
  await say('你真可爱', restored)
  assert.equal((await say('我们说正事吧', restored)).emotion, 'neutral')
  assert.deepEqual(warnings, [])
  assert.equal(memory.relationship.stage, '')
})

test('空闲按时间平复，重启不续期，关闭延续后仍能显示当前表情', async t => {
  const { say, memory, advance, load } = fixture(t)
  const first = await say('你真可爱')
  advance(300)
  assert.equal(memory.feeling.intensity, first.intensity / 2)
  assert.equal(load().feeling.fadeSeconds, 300)
  advance(301)
  assert.equal(load().feeling.emotion, 'neutral')
  assert.equal((await say('嗯，我在听')).emotion, 'neutral')
  const off = load({ EMOTION_DURATION:'off' })
  assert.equal((await say('你真可爱', off)).emotion, 'shy')
  assert.equal((await say('嗯，我在听', off)).emotion, 'neutral')
  assert.equal(load().feeling.emotion, 'neutral')
})

test('同日近期重复不计，单日封顶，跨日熟悉后仍用指定称呼，清空和重置互相独立', async t => {
  const { say, load, advance, memory } = fixture(t, { SHOW_FAMILIARITY:'true' })
  await say('以后叫我小林')
  await say('你好')
  await say('你 好！')
  assert.equal(load().bond.total, 2)
  for (const text of ['晚安','太好了','你真可爱','今天好累']) await say(text)
  assert.equal(memory.bond.total, 4)
  assert.equal(memory.relationship.stage, '初识')
  for (let i = 2; i <= 7; i++) {
    advance(86400)
    const m = load()
    await say('你好', m)
    await say('晚安', m)
    if (i === 3) assert.equal(m.relationship.stage, '渐熟')
  }
  const m = load()
  assert.equal(m.bond.days, 7)
  assert.equal(m.bond.total, 16)
  assert.equal(m.relationship.stage, '熟悉')
  assert.match((await say('你好', m)).speech, /^小林，来啦/)
  m.manage('clearHistory')
  assert.equal(load().relationship.stage, '熟悉')
  assert.deepEqual(load().data.history, [])
  await say('我喜欢红茶', m)
  const before = m.data
  m.manage('resetBond')
  assert.deepEqual(load().data, before)
  assert.equal(load().relationship.stage, '初识')
  assert.equal(load().bond, undefined)
  await say('嗨', m)
  m.manage('clear')
  assert.equal(load().bond, undefined)
  assert.equal(load().name(''), '')
})

test('无痕不读写情感存档，屏幕、隐私、回忆和无法回答的消息不推进进度', async t => {
  const { say, load, memory } = fixture(t, { SHOW_FAMILIARITY:'true', EMOTION_ONLINE:'true' })
  await say('你真可爱')
  const before = fs.readFileSync(memory.file)
  const hidden = load({ PRIVATE_MODE:'true' })
  assert.equal(hidden.bond, undefined)
  assert.equal(hidden.relationship.stage, '')
  assert.equal(context(hidden, '你好').情绪参考, undefined)
  assert.equal((await say('嗯，我在听', hidden)).emotion, 'neutral')
  assert.throws(() => hidden.manage('resetBond'), /无痕/)
  assert.deepEqual(fs.readFileSync(memory.file), before)
  const bond = memory.bond
  for (const text of ['看看屏幕','我好累，验证码 123456','你记得什么','本地没法回答的问题']) await say(text)
  assert.deepEqual(load().bond, bond)
  assert.equal(context(memory, '看看屏幕', { scene:'例子' }).相处语气, undefined)
})

test('在线提示默认关闭，允许后只带语气和情绪，模型答非所问时不延续嬉笑，取消和失败不推进', async t => {
  const { memory, load, say, turn, warnings } = fixture(t, online)
  assert.equal(context(memory, '嗯').相处语气, undefined)
  const m = load({ EMOTION_ONLINE:'true' })
  const calls = []
  let finish
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    calls.push(JSON.parse(init.body))
    if (calls.length === 6) return new Promise(resolve => { finish = resolve })
    if (calls.length === 7) throw Error()
    return answer(JSON.stringify({ emotion:'happy', intensity:.8, speech:'嗯，我在。', speech_ja:'はい、いますよ。' }))
  })
  await say('你好', m)
  const data = context(m, '嗯')
  assert.equal(data.情绪参考, 'happy')
  assert.match(data.相处语气, /温柔/)
  assert.doesNotMatch(JSON.stringify(data), /days|total|intensity|初识/)
  assert.equal((await say('你今天真可爱', m)).emotion, 'shy')
  assert.equal((await say('嗯，我在听', m)).emotion, 'shy')
  assert.equal((await say('说正事，帮我看看代码', m)).emotion, 'neutral')
  assert.equal((await say('今天面试没过，有点难过', m)).emotion, 'sad')
  const old = m.bond
  const late = say('下一轮', m)
  turn.stop()
  finish(answer('迟到'))
  await late
  await say('你真可爱', m)
  assert.equal(warnings.length, 1)
  assert.deepEqual(load().bond, old)
  assert.equal(calls.length, 7)
})

test('主动问候承接情绪，不增加相处计数，静音后不合成', async t => {
  const { memory, dir, now, say, advance } = fixture(t, { PROACTIVE_MINUTES:'5', EMOTION_ONLINE:'true' })
  await say('我有点难过')
  const before = memory.bond
  const cfg = config({ ...online, PROACTIVE_MINUTES:'5', EMOTION_ONLINE:'true' })
  let greeted, data
  const company = new Initiative(dir, cfg, memory, (kind, value) => { if (kind === 'greeting') greeted = value }, now)
  const net = t.mock.method(globalThis, 'fetch', async (_, init) => {
    data = JSON.parse(JSON.parse(init.body).messages[1].content)
    return answer(JSON.stringify({speech:'你忙你的，我在这儿。',speech_ja:'そばにいますよ。'}))
  })
  advance(300)
  await company.tick(true, true, 7)
  assert.equal(data.情绪参考, 'sad')
  assert.equal(data.话题, '安静地陪伴')
  assert.equal(greeted.emotion, 'sad')
  assert.equal(greeted.speech, '你忙你的，我在这儿。')
  assert.deepEqual(memory.bond, before)
  assert.equal(net.mock.callCount(), 1)
})

test('情绪选项校验和重启，关闭语音联动保留用户语速与音调', async t => {
  const { dir } = fixture(t)
  const settings = new Settings(dir, {})
  for (const bad of [{ EMOTION_DURATION:'bad' }, { EMOTION_VOICE:'no' }, { EMOTION_ONLINE:'1' }, { SHOW_FAMILIARITY:'ok' }])
    assert.throws(() => settings.save(bad))
  settings.save({ EMOTION_DURATION:'long', EMOTION_VOICE:'false', SHOW_FAMILIARITY:'true' })
  const cfg = config({ ...new Settings(dir, {}).env, TTS_PROVIDER:'api', TTS_BASE_URL:online.LLM_BASE_URL,
    TTS_API_KEY:'test-key', TTS_MODEL:'mock', TTS_VOICE:'example', TTS_RATE:'1.2', TTS_PITCH:'1.1' })
  assert.deepEqual(cfg.emotion, { seconds:1800, voice:false, online:false, show:true })
  let speed
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    speed = JSON.parse(init.body).speed
    const wav = Buffer.alloc(48)
    wav.write('RIFF'); wav.write('WAVEfmt ',8); wav.writeUInt32LE(16000,24); wav.writeUInt16LE(1,20); wav.writeUInt16LE(2,32)
    return new Response(wav)
  })
  const reply = { emotion:'shy', intensity:1, speech:'嗯' }
  assert.equal((await synthesize(cfg, reply)).readUInt32LE(24), 17600)
  assert.equal(speed, 1.2 / 1.1)
  cfg.emotion.voice = true
  assert.ok((await synthesize(cfg, reply)).readUInt32LE(24) > 17600)
})

test('v0.4 存档原地升级，保留原对话，旧消息不追溯计入', t => {
  const { load, memory } = fixture(t)
  memory.remember('以后叫我小林', '好')
  const db = new DatabaseSync(memory.file)
  try { db.exec('DROP TABLE bond; ALTER TABLE turns DROP COLUMN bondDay') }
  finally { db.close() }
  const m = load()
  assert.deepEqual(m.data, memory.data)
  assert.equal(m.bond, undefined)
  assert.equal(m.name(''), '小林')
})
