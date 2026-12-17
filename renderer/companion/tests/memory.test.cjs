'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const os = require('node:os')
const path = require('node:path')
const { DatabaseSync } = require('node:sqlite')
const { Memory } = require('../services/memory.cjs')
const { config } = require('../services/config.cjs')
const { messages, chat } = require('../services/dialogue.cjs')
const { Conversation } = require('../services/conversation.cjs')

function fixture(t) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-memory-'))
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }))
  return { dir, legacy: path.join(dir, 'memory.json'), load: (n = 10, cfg = {}) => new Memory(dir, n, cfg) }
}
function context(m, q) {
  return JSON.parse(messages(m, config({}), q)[0].content.split('\n参考数据 ')[1])
}

test('同一饮品只保留最新偏好，重新喜欢后也不会带出旧结论', t => {
  const { load } = fixture(t)
  const m = load()
  for (const text of ['我喜欢茉莉拿铁', '我喜欢喝红茶', '我现在不喜欢喝茉莉拿铁了']) m.remember(text, '好')
  const after = load()
  assert.deepEqual(after.data.entries.map(e => e.text), ['我现在不喜欢喝茉莉拿铁了', '我喜欢喝红茶'])
  assert.deepEqual(context(after, '我喜欢什么？').记忆.map(e => e.内容), ['我喜欢喝红茶'])
  assert.deepEqual(context(after, '我不喜欢什么？').记忆.map(e => e.内容), ['我现在不喜欢喝茉莉拿铁了'])
  assert.doesNotMatch(JSON.stringify(messages(after, config({}), '我现在还喜欢茉莉拿铁吗？')), /我喜欢茉莉拿铁/)
  after.remember('我又喜欢茉莉拿铁了。', '好的')
  assert.deepEqual(load().data.entries.map(e => e.text), ['我又喜欢茉莉拿铁了', '我喜欢喝红茶'])
})

test('省略对象的更正仅针对紧邻的单项偏好，遇到多项、换话题或屏幕就停止推断', async t => {
  const { load } = fixture(t)
  const m = load()
  m.remember('我喜欢喝茉莉拿铁', '好')
  assert.match((await chat(config({}), m, '不喜欢了')).speech, /不喜欢茉莉拿铁了/)
  assert.equal(context(m, '不喜欢了').记忆.length, 1)
  m.remember('不喜欢了', '好的')
  assert.deepEqual(load().data.entries.map(e => e.text), ['我不喜欢茉莉拿铁了'])
  m.remember('我喜欢苹果，我喜欢梨子', '好')
  m.remember('我不喜欢了', '哪一样？')
  m.remember('喜欢红茶', '好')
  m.remember('你今天好吗', '好')
  m.remember('现在不喜欢了', '哪一样？')
  m.remember('我喜欢柠檬水', '好')
  m.remember('看一下屏幕', '好', true)
  m.remember('不喜欢了', '哪一样？')
  assert.deepEqual(load().data.entries.map(e => e.text), ['我喜欢柠檬水', '我喜欢红茶', '我喜欢梨子', '我喜欢苹果', '我不喜欢茉莉拿铁了'])
})

test('打车、叫外卖及语音错字不改称呼，明确的新称呼仍然生效', t => {
  const { load } = fixture(t)
  const m = load()
  m.remember('我叫小林', '好')
  for (const text of ['我叫了出租车', '我叫了一辆出租车。', '我叫了出粗车', '我叫辆网约车', '我叫了个外卖', '我叫你帮忙', '我叫什么名字？']) {
    m.remember(text, '好')
    assert.equal(m.name(''), '小林', text)
  }
  m.remember('从现在开始叫我小雪吧。', '好')
  assert.equal(load().name(''), '小雪')
})

test('喜欢红茶、陈述加追问会记档，提问、假设、他人喜好不会误记', t => {
  const { load } = fixture(t)
  const m = load()
  for (const text of ['喜欢红茶', '我喜欢喝酸梅汤，你呢？', '喜欢绿茶吗？', '如果我喜欢拿铁呢？',
    '我室友说，喜欢咖啡', '不要记住，我喜欢可乐。', '我喜欢雪碧，验证码 123456']) m.remember(text, '好')
  assert.deepEqual(load().data.entries.map(e => e.text), ['我喜欢喝酸梅汤', '我喜欢红茶'])
  assert.ok(context(m, '我在奶茶店，你来替我点单吧。').记忆.some(e => e.内容 === '我喜欢红茶'))
})

test('桌宠对话连续更正后，界面、重启后的数据库和后续请求使用同一份偏好', async t => {
  const { load } = fixture(t)
  const m = load()
  const cfg = config({ TTS_PROVIDER: 'off' })
  let shown
  const turn = new Conversation((event, value) => {
    if (event === 'memory') shown = value
  }, (area, err) => assert.fail(area + ' ' + err.message))
  for (const value of ['以后叫我小林', '我叫了出粗车', '我喜欢茉莉拿铁', '不喜欢了', '喜欢红茶'])
    await turn.run({ action: 'send', value }, cfg, m, { once: false })
  assert.deepEqual(shown.map(e => e.text), ['小林', '我喜欢红茶', '我不喜欢茉莉拿铁了'])
  const restart = load()
  assert.deepEqual(restart.data.entries, shown)
  const next = JSON.stringify(messages(restart, cfg, '我在奶茶店，帮我点杯饮品。'))
  assert.match(next, /我喜欢红茶/)
  assert.match(next, /我不喜欢茉莉拿铁了/)
  assert.doesNotMatch(next, /我喜欢茉莉拿铁/)
})

function oldDatabase(dir, entries, users) {
  const db = new DatabaseSync(path.join(dir, 'memory.sqlite'))
  try {
    db.exec(`CREATE TABLE entries(id INTEGER PRIMARY KEY AUTOINCREMENT,kind TEXT,text TEXT,day TEXT,source TEXT);
      CREATE UNIQUE INDEX profiles ON entries(text) WHERE kind='profile';
      CREATE TABLE turns(id INTEGER PRIMARY KEY,user TEXT,speech TEXT,local INTEGER);
      PRAGMA user_version=1;`)
    for (const [kind, text, source = '对话'] of entries)
      db.prepare("INSERT INTO entries(kind,text,source,day) VALUES(?,?,?,'2026-12-17')").run(kind, text, source)
    for (const user of users) db.prepare("INSERT INTO turns(user,speech,local) VALUES(?,'好',1)").run(user)
  } finally { db.close() }
}

test('旧库首次升级合并重复偏好，从打车前的明确自我介绍恢复称呼，无痕不触碰原库', t => {
  const { dir, load } = fixture(t)
  oldDatabase(dir, [['name', '了一辆出租车'], ['profile', '我喜欢茉莉拿铁'], ['profile', '我不喜欢茉莉拿铁了'],
    ['profile', '我喜欢红茶'], ['profile', '我不喜欢了'], ['event', '周末去旅行']],
  ['以后叫我小林', '我叫了一辆出租车', '我喜欢红茶', '我不喜欢了'])
  const before = fs.readFileSync(path.join(dir, 'memory.sqlite'))
  const hidden = load(10, { private: true })
  assert.deepEqual(fs.readFileSync(hidden.file), before)
  const m = load()
  assert.equal(m.name(''), '小林')
  assert.deepEqual(m.data.entries.map(e => e.text), ['小林', '周末去旅行', '我不喜欢红茶了', '我不喜欢茉莉拿铁了'])
  assert.deepEqual(load().data, m.data)
})

test('出租车误名无证据时回到备用称呼，保留手动指定的称呼', t => {
  for (const source of ['手动', '对话']) {
    const { dir, load } = fixture(t)
    oldDatabase(dir, [['name', '了出粗车', source]], [])
    assert.equal(load().name('小岚'), source === '手动' ? '了出粗车' : '小岚')
  }
})

test('首次导入旧摘要和最近对话，原文件不动，清空后重启不重复导入', t => {
  const { legacy, load } = fixture(t)
  const saved = JSON.stringify({
    summary: '称呼：小林\n2026-10-10 你说过：我喜欢曲奇\n2026-10-11 你说过：周五有面试\n上次话题：不要重复\n手写备注',
    history: [{ user: '旧话题', speech: '旧回复' }, { user: '近况', speech: '早安' }]
  })
  fs.writeFileSync(legacy, saved)
  const m = load(1)
  assert.equal(fs.readFileSync(m.file).subarray(0, 15).toString(), 'SQLite format 3')
  assert.equal(m.name(''), '小林')
  assert.equal(m.data.history.length, 1)
  assert.equal(m.data.entries.length, 4)
  assert.equal(m.recall('面试')[0].day, '2026-10-11')
  assert.equal(m.recall('曲奇')[0].kind, 'profile')
  assert.doesNotMatch(JSON.stringify(messages(m, config({}), '你好')), /近况|手写备注|曲奇|面试/)
  m.manage('clear')
  assert.deepEqual(load().data, { entries: [], history: [] })
  assert.equal(fs.readFileSync(legacy, 'utf8'), saved)
})

test('坏旧档拒绝写入，修正后可以重新迁移', t => {
  const { load, legacy } = fixture(t)
  fs.writeFileSync(legacy, '{"summary":"旧档","history":[{}]}')
  const bad = load()
  assert.throws(() => bad.remember('叫我小青', '嗯'), /保护/)
  assert.equal(fs.readFileSync(legacy, 'utf8'), '{"summary":"旧档","history":[{}]}')
  fs.writeFileSync(legacy, '{"summary":"称呼：小雨","history":[]}')
  assert.equal(load().name(''), '小雨')
})

test('超过最近对话轮数，相关记忆仍能命中。向在线接口只发送称呼和相关项', async t => {
  const { load } = fixture(t)
  const m = load(1)
  m.remember('叫我小林，我不喝咖啡，周五有面试，我喜欢爬山', '我知道了')
  m.remember('今天好累', '辛苦了')
  const after = load()
  const cfg = config({ LLM_BASE_URL: 'https://example.com/v1', LLM_MODEL: 'test', LLM_API_KEY: 'mock-test-key' })
  let payload
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    payload = JSON.parse(init.body)
    return Response.json({ choices: [{ message: { content: '可以喝些温水。' } }] })
  })
  await chat(cfg, after, '面试前喝点什么好？')
  const sent = JSON.stringify(payload)
  for (const value of ['小林', '我不喝咖啡', '周五有面试', '今天好累']) assert.ok(sent.includes(value))
  assert.doesNotMatch(sent, /爬山/)
  assert.deepEqual(context(after, '早安').记忆, [])
  assert.match((await chat(config({}), after, '你记得我的面试吗？')).speech, /周五有面试/)
})

test('限制条数和字数，未命中的档案不会随最近历史整段外发', t => {
  const { load } = fixture(t)
  const m = load()
  m.remember('我喜欢抹茶，周五有面试', '记住了')
  m.remember('面试前注意什么？', '上次提到的面试是周五。')
  assert.doesNotMatch(JSON.stringify(messages(m, config({}), '你好')), /抹茶|面试/)
  for (let i = 1; i <= 6; i++)
    m.manage('save', { kind: 'event', text: '面试' + i + '次' + '练习'.repeat(100) })
  const matches = context(m, '上次面试的情况').记忆
  assert.equal(matches.length, 3)
  assert.ok(matches.every(e => e.内容.length === 120 && e.类别 === '事件'))
  assert.doesNotMatch(JSON.stringify(messages(m, config({}), '看看面试页面', { scene: '网页' })), /面试6次|练习/)
})

test('无痕启动不创建数据库，无痕、屏幕、敏感内容、提问和模型回复不提取档案', t => {
  const { dir, load } = fixture(t)
  const cfg = config({ PRIVATE_MODE: 'true', USER_NAME: '备用称呼' })
  const hidden = load(10, cfg)
  hidden.remember('叫我小林', '好的')
  assert.throws(() => hidden.manage('save', { kind: 'name', text: '小林' }), /无痕/)
  assert.deepEqual(fs.readdirSync(dir), [])
  const m = load()
  m.remember('叫我小林', '好的', true)
  for (const text of ['我喜欢什么', '如果我喜欢芒果', '我叫什么名字？', '我喜欢抹茶，验证码 123456', '他说他喜欢咖啡', '别记住我喜欢红茶'])
    m.remember(text, '我喜欢米饭')
  assert.deepEqual(m.data.entries, [])
  m.remember('叫我晴天，我喜欢曲奇', '好的')
  assert.doesNotMatch(JSON.stringify(messages(m, cfg, '说说我的偏好')), /备用称呼|晴天|曲奇|米饭/)
})

test('更名称呼、重复去除、编辑回滚、逐条删除与清空对话', t => {
  const { load } = fixture(t)
  const m = load()
  m.remember('我叫小林', '嗯')
  m.remember('以后叫我小月吧', '嗯')
  m.remember('我喜欢蓝莓', '蓝莓很好吃')
  m.remember('我喜欢蓝莓', '记住了')
  assert.equal(m.name(''), '小月')
  assert.equal(m.data.entries.length, 2)
  const item = m.data.entries.find(e => e.kind === 'profile')
  for (const invalid of [{ text: '密码 abc' }, { day: '2026-02-30' }, { kind: 'name' }]) {
    assert.throws(() => m.manage('save', { ...item, ...invalid }))
    assert.deepEqual(load().data, m.data)
  }
  m.manage('save', { ...item, text: '我喜欢草莓' })
  assert.doesNotMatch(JSON.stringify(load().data), /蓝莓/)
  assert.throws(() => m.manage('remove', { id: item.id }), /更新/)
  m.manage('remove', m.recall('草莓')[0])
  assert.doesNotMatch(JSON.stringify(load().data), /草莓/)
  m.manage('clearHistory')
  assert.equal(load().name(''), '小月')
  assert.deepEqual(load().data.history, [])
})

test('本地回忆不交给外部朗读，也不重复写进历史', async t => {
  const { load } = fixture(t)
  const m = load()
  m.remember('我喜欢梨子', '嗯')
  m.manage('clearHistory')
  const events = []
  const turn = new Conversation((event, value) => { if (event === 'reply') events.push(value) }, () => assert.fail('不应请求朗读'))
  const cfg = config({ TTS_PROVIDER: 'api', TTS_VOICE: 'test', TTS_MODEL: 'test', TTS_API_KEY: 'test', TTS_BASE_URL: 'https://example.com' })
  const fetch = t.mock.method(globalThis, 'fetch', () => { throw Error() })
  await turn.run({ action: 'send', value: '我喜欢什么' }, cfg, m, { once: false })
  assert.match(events[0].speech, /梨子/)
  assert.equal(fetch.mock.callCount(), 0)
  assert.deepEqual(m.data.history, [])
})
