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

test('Cubism 原生九轴独立生效，检查转头过渡、遮挡与极限组合下的网格方向', {
  skip: !fs.existsSync(path.join(root, 'assets/models/Monica/Monica-v077.moc3')) && '需要原生九轴模型'
}, async t => {
  let rig
  await loadModel(undefined, value => { rig = value })
  assert.ok(rig, '意外退回兼容模型')
  t.after(() => rig.close())
  const pose = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0]
  const frame = () => new Float32Array(Uint8Array.from(Buffer.from(rig.update(pose), 'base64')).buffer)
  const rest = frame()
  const head = rig.meshes[3]
  assert.ok(head.uv.length > 2000)
  assert.throws(() => rig.update([NaN]))
  for (let axis = 0; axis < 9; axis++) {
    pose[axis] = axis < 3 ? 30 : 10
    const p = frame()
    const mesh = axis < 3 ? head : rig.meshes[1]
    assert.ok(mesh.uv.some((_, i) => {
      const k = mesh.offset + i + 1
      return Math.abs(p[k] - rest[k]) > 3
    }), 'inactive axis ' + axis)
    pose[axis] = 0
  }
  function checkMesh(p) {
    for (const { offset, indices } of rig.meshes) {
      if (p[offset] === 0) continue
      for (let i = 0; i < indices.length; i += 3) {
        const a = offset + 1 + 2 * indices[i]
        const b = offset + 1 + 2 * indices[i+1]
        const c = offset + 1 + 2 * indices[i+2]
        const area = (p[b]-p[a])*(p[c+1]-p[a+1]) - (p[c]-p[a])*(p[b+1]-p[a+1])
        if (!(area < 0)) assert.fail('翻折或非法顶点 ' + offset + '/' + i + ' ' + pose.join(','))
      }
    }
  }
  const nose = head.offset + 1 + 2 * (28 * (head.cols + 1) + 20)
  for (const pitch of [-30, 0, 30]) {
    pose[1] = pitch
    let last
    for (let i = -40; i <= 40; i++) {
      pose[0] = i * .75
      const p = frame()
      checkMesh(p)
      if (i !== -40) assert.ok(p[nose] > last && p[nose] - last < 5)
      if (i === 0 || Math.abs(i) === 40) {
        assert.equal(p[rig.meshes[10].offset], i > 0 ? 1 : 0)
        assert.equal(p[rig.meshes[11].offset], i < 0 ? 1 : 0)
      }
      last = p[nose]
    }
  }
  for (let mask = 0; mask < 512; mask++) {
    for (let i = 0; i < 9; i++) pose[i] = (mask & (1 << i) ? 1 : -1) * (i < 3 ? 30 : 10)
    checkMesh(frame())
  }
  pose.fill(0, 0, 9)
  assert.deepEqual(frame(), rest)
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

test('v0.7 保持原模型姿态、贴图坐标与发根，发梢可独立向两侧摆动', {
  skip: !fs.existsSync(path.join(root, 'assets/models/Monica/Monica-v07.moc3')) && '需要本机 v0.7 工程导出'
}, async t => {
  const assets = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-rig-'))
  t.after(() => fs.rmSync(assets, { recursive: true, force: true }))
  for (const file of ['core/live2dcubismcore.min.js', ...['model3.json', 'cdi3.json', 'moc3'].map(ext => 'models/Monica/Monica.' + ext)]) {
    fs.mkdirSync(path.dirname(path.join(assets, file)), { recursive: true })
    fs.copyFileSync(path.join(root, 'assets', file), path.join(assets, file))
  }
  const original = await loadModel(assets)
  const rig = await loadModel()
  assert.deepEqual(rig.parts.filter(p => p.hair).map(p => p.name), ['04_Braid_R', '05_Braid_L', '06_Ahoge'])
  for (const { hair, ...part } of rig.parts) {
    assert.deepEqual(part, original.parts[part.order])
    if (!hair) continue
    assert.equal(hair.length, 4)
    for (const [i, xy] of hair.entries()) {
      const rest = part.frames[1 + 2 * (i % 2)].xy
      const anchor = part.name === '06_Ahoge' ? 4 : 0
      assert.deepEqual(xy.slice(anchor, anchor + 4), rest.slice(anchor, anchor + 4))
      for (const j of [4 - anchor, 6 - anchor])
        assert.ok((xy[j] - rest[j]) * (i < 2 ? -1 : 1) > 10)
    }
  }
  // A mistakenly copied old rig has parameter names but no hair keyforms.
  fs.copyFileSync(path.join(assets, 'models/Monica/Monica.moc3'), path.join(assets, 'models/Monica/Monica-v07.moc3'))
  assert.deepEqual(await loadModel(assets), original)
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
