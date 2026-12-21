'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const os = require('node:os')
const path = require('node:path')
const { config, root } = require('../services/config.cjs')
const { Memory } = require('../services/memory.cjs')
const { chat, messages, stream } = require('../services/dialogue.cjs')
const { loadModel } = require('../services/model.cjs')

test('源码版没有角色素材时不加载 Cubism', async () => {
  assert.equal(await loadModel(path.join(__dirname, 'absent-assets')), null)
})

test('Cubism 运行模型导出真实顶点、图层顺序和四个参数的端点', {
  skip: !fs.existsSync(path.join(root, 'assets/models/Monica/Monica.model3.json')) && '需要本地模型'
}, async () => {
  const { parts, atlas } = await loadModel()
  assert.equal(atlas, 'Monica.2048/texture_00.png')
  assert.equal(parts.length, 9)
  for (const [i, part] of parts.entries()) {
    assert.equal(part.order, i)
    assert.equal(part.uv.length, 8)
    assert.ok(part.uv.every(v => v >= 0 && v <= 1))
    const [closed, open, inhaleClosed, inhaleOpen] = part.frames
    assert.notDeepEqual(open.xy, inhaleOpen.xy)
    assert.equal(open.opacity, 1)
    assert.equal(inhaleOpen.opacity, 1)
    assert.equal(closed.opacity, i < 6 ? 1 : 0)
    assert.equal(inhaleClosed.opacity, closed.opacity)
    if (i >= 6) assert.ok(open.xy[7] - open.xy[3] > closed.xy[7] - closed.xy[3])
  }
})

function fixture(t) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-'))
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }))
  return () => new Memory(dir, 2)
}

test('空配置可用、屏幕默认关、情绪及不猜画面', async t => {
  const cfg = config({})
  assert.equal(cfg.enabled, false)
  assert.equal(cfg.interval, 10000)
  assert.ok(path.isAbsolute(config({ WHISPER_PYTHON: '.venv/Scripts/python.exe' }).stt.python))
  assert.ok(cfg.notices.some(x => x.includes('LLM')))
  const m = fixture(t)()
  assert.equal((await chat(cfg, m, '今天好累')).emotion, 'worried')
  assert.equal((await chat(cfg, m, '看看这个网页')).speech, '我这边没看清')
})
test('记忆重启、截断历史、编辑及清空', t => {
  const load = fixture(t)
  const m = load()
  m.remember('以后叫我小林吧，我喜欢曲奇', '好', false)
  m.remember('明天有一场考试', '加油', false)
  m.remember('今天好累', '我在', false)
  const stored = load()
  assert.equal(stored.name(''), '小林')
  assert.ok(stored.data.entries.some(e => e.kind === 'profile' && e.text.includes('曲奇')))
  assert.ok(stored.data.entries.some(e => e.kind === 'event' && e.text.includes('考试')))
  assert.equal(stored.data.history.length, 2)
  const ctx = messages(stored, config({}), '你好', { scene: '数学', ocr: '三角形' })
  assert.deepEqual(ctx.map(x=>x.role), ['system','user'])
  assert.doesNotMatch(JSON.stringify(ctx), /曲奇|考试/)
  assert.match(ctx[0].content, /三角形/)
  assert.deepEqual(JSON.parse(ctx.at(-1).content), { 近期对话:[{用户:'今天好累',莫妮卡:'我在'}], 本轮消息:'你好' })
  stored.manage('save', { id: stored.data.entries[0].id, kind: 'name', text: '小米' })
  assert.equal(load().name(''), '小米')
  stored.manage('clear')
  assert.deepEqual(load().data, { entries: [], history: [] })
})
test('损坏的记忆不会被覆盖', t => {
  const load = fixture(t)
  const m = load()
  fs.writeFileSync(m.file, '{')
  assert.throws(() => load().manage('clear'), /保护/)
  assert.equal(fs.readFileSync(m.file, 'utf8'), '{')
})
test('重启后可以回忆称呼和重要话题，询问名字不会覆盖原记录', async t => {
  const load = fixture(t)
  const m = load()
  m.remember('以后叫我小林吧', '好', false)
  m.remember('明天我有一场重要的面试', '嗯', false)
  const cfg = config({})
  const memory = load()
  const who = await chat(cfg, memory, '我叫什么名字')
  assert.match(who.speech, /小林/)
  memory.remember('我叫什么名字', who.speech, false)
  assert.equal(load().name(''), '小林')
  assert.match((await chat(cfg, load(), '上次我们聊了什么')).speech, /面试/)
  assert.match((await chat(cfg, load(), '上次重要的话题是什么')).speech, /面试/)
})
test('SSE 逐字节分块、转义、空增量和末行', async () => {
  const s = JSON.stringify({ speech: '你好\n“嗯” "🌙"' })
  const wire = Array.from(s, content => 'data: ' + JSON.stringify({ choices: [{ delta: { content } }] }) + '\r\n\r\n').join('') + 'data: [DONE]'
  const output = []
  const res = new Response(new ReadableStream({ start(ctrl) {
    for (const byte of Buffer.from(wire)) ctrl.enqueue(Uint8Array.of(byte))
    ctrl.close()
  } }))
  assert.equal(await stream(res, x => output.push(x)), s)
  assert.equal(output[0], '你')
  assert.equal(output.at(-1), JSON.parse(s).speech)
})
