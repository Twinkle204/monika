'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const http = require('node:http')
const { once } = require('node:events')
const { config } = require('../services/config.cjs')
const { chat, offline, testConnection } = require('../services/dialogue.cjs')
const { Watcher, describe, redact } = require('../services/screen.cjs')
const { synthesize, transcribe, prosody } = require('../services/voice.cjs')
const { request } = require('../services/api.cjs')

async function local(t) {
  const calls = []
  const server = http.createServer(async (req, res) => {
    const chunks = []
    for await (const chunk of req) chunks.push(chunk)
    const text = Buffer.concat(chunks).toString()
    const payload = req.headers['content-type'] === 'application/json' ? JSON.parse(text) : text
    calls.push({ path: req.url, auth: req.headers.authorization, payload })
    if (payload.model === 'delayed-probe') {
      await new Promise(resolve => setTimeout(resolve, 100))
      res.writeHead(200, { 'Content-Type': 'text/event-stream' })
      return res.end('data: {"choices":[{"delta":{"content":"OK"}}]}\n\ndata: [DONE]\n\n')
    }
    if (req.url.endsWith('/audio/transcriptions')) return res.end(JSON.stringify({ text: '今天好累' }))
    if (req.url.endsWith('/audio/speech')) {
      const wav = Buffer.alloc(48)
      wav.write('RIFF'); wav.write('WAVEfmt ', 8); wav.writeUInt32LE(16000, 24)
      wav.writeUInt16LE(1, 20); wav.writeUInt16LE(2, 32)
      return res.end(wav)
    }
    if (req.url.endsWith('/invalid')) return res.writeHead(401).end('do-not-expose')
    if (payload.model === 'camera') {
      const content = JSON.stringify({ scene: '一份讲义', ocr: '数学\n密码 abc\nme@example.com', clear: true })
      return res.end(JSON.stringify({ choices: [{ message: { content } }] }))
    }
    res.writeHead(200, { 'Content-Type': 'text/event-stream' })
    for (const content of ['{"emotion":"worried","speech":"我在', '这里。","intensity":1.5,"action":"点头","look_at_screen":false}']) {
      res.write('data: ' + JSON.stringify({ choices: [{ delta: { content } }] }) + '\n\n')
    }
    res.end('data: [DONE]\n\n')
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  t.after(() => { server.close(); server.closeAllConnections() })
  const env = { TTS_PROVIDER: 'api', TTS_VOICE: 'test' }
  for (const [service, model] of Object.entries({ LLM: 'dialogue', STT: 'mic', TTS: 'speech', VISION: 'camera' })) {
    env[service + '_BASE_URL'] = 'http://127.0.0.1:' + server.address().port + '/v1/'
    env[service + '_API_KEY'] = 'test-' + model
    env[service + '_MODEL'] = model
  }
  return { cfg: config(env), calls }
}

test('测试已保存的连接使用配置的超时，能等到延迟的流式响应', async t => {
  const { cfg } = await local(t)
  cfg.llm.model = 'delayed-probe'
  const timer = t.mock.method(AbortSignal, 'timeout')
  await testConnection(cfg)
  assert.equal(timer.mock.calls[0].arguments[0], cfg.timeout)
})

test('本地兼容接口串联 ASR、视觉、流式 JSON、TTS，仅视觉接收图片', async t => {
  const { cfg, calls } = await local(t)
  assert.deepEqual(cfg.notices, [])
  const text = await transcribe(cfg, Buffer.from('fake-audio'))
  const scene = await describe(cfg, Buffer.from('fake-pixels'))
  assert.match(scene.ocr, /数学/)
  assert.doesNotMatch(scene.ocr, /abc|@/)
  const partials = []
  const m = { name: () => '小林', recall: () => [{ kind: 'profile', text: '不喝咖啡' }], data: { history: [] } }
  const result = await chat(cfg, m, text, scene, s => partials.push(s))
  assert.deepEqual(partials, ['我在', '我在这里。'])
  assert.deepEqual(result, { speech: '我在这里。', action: '点头', emotion: 'worried', intensity: 1, look_at_screen: false })
  const output = await synthesize(cfg, result)
  assert.equal(output.toString('ascii', 0, 4), 'RIFF')
  assert.deepEqual(calls.map(c => c.auth), ['mic', 'camera', 'dialogue', 'speech'].map(k => 'Bearer test-' + k))
  assert.deepEqual(calls.map(c => c.path), ['/v1/audio/transcriptions', '/v1/chat/completions', '/v1/chat/completions', '/v1/audio/speech'])
  assert.match(calls[0].payload, /voice.wav/)
  assert.match(calls[0].payload, /fake-audio/)
  assert.match(JSON.stringify(calls[1].payload), /data:image/)
  const context = calls[2].payload.messages
  assert.equal(calls[2].payload.response_format, undefined)
  assert.doesNotMatch(JSON.stringify(context), /data:image|image_url/)
  assert.match(context[0].content, /小林/)
  assert.doesNotMatch(JSON.stringify(context), /不喝咖啡/)
  assert.match(context[0].content, /一份讲义/)
  assert.equal(context.at(-1).content, '今天好累')
  assert.equal(calls[3].payload.input, result.speech)
  assert.ok(output.readUInt32LE(24) < 16000)
})
test('DeepSeek 按 JSON 请求，历史不再示范本地兜底回复，空白时只重试一次', async t => {
  const cfg = config({ LLM_BASE_URL: 'https://api.deepseek.com/v1', LLM_MODEL: 'deepseek-flash', LLM_API_KEY: 'test' })
  const memory = { name: () => '', recall: () => [], data: { history: [
    { user: '早上好', speech: '早安。' },
    { user: '你是谁', speech: offline('你是谁').speech }
  ] } }
  const calls = []
  t.mock.method(globalThis, 'fetch', async (_, init) => {
    calls.push(JSON.parse(init.body))
    if (calls.length === 1) return new Response('data: {"choices":[{"delta":{"content":"  "}}]}\n\ndata: [DONE]\n')
    return Response.json({ choices: [{ message: { content: '我是莫妮卡。' } }] })
  })
  const result = await chat(cfg, memory, '你是谁？')
  assert.deepEqual(calls[0].response_format, { type: 'json_object' })
  assert.deepEqual(calls[0].messages.map(m=>m.role), ['system','user'])
  assert.deepEqual(JSON.parse(calls[0].messages[1].content), { 近期对话:[{用户:'早上好',莫妮卡:'早安。'}], 本轮消息:'你是谁？' })
  assert.doesNotMatch(JSON.stringify(calls[0].messages), /只能在本地/)
  assert.equal(memory.data.history.length, 2)
  assert.equal(calls.length, 2)
  assert.equal(calls[1].response_format, undefined)
  assert.equal(calls[1].stream, false)
  assert.equal(result.speech, '我是莫妮卡。')
  assert.equal(result.emotion, 'neutral')
})
test('普通文字保留，忽略推理字段，拒绝截断、空响应和损坏的 JSON', async t => {
  const cfg = config({ LLM_BASE_URL: 'http://localhost:8010', LLM_MODEL: 'test', LLM_API_KEY: 'test' })
  const memory = { name: () => '', recall: () => [], data: { history: [] } }
  const responses = [
    new Response('data: {"choices":[{"delta":{"reasoning_content":"hidden"}}]}\n\ndata: {"choices":[{"delta":{"content":"我是莫妮卡。"}}]}\n'),
    Response.json({ choices: [{ message: { content: '回答如下\n```json\n{"speech":"你好","emotion":"shy"}\n```' } }] }),
    Response.json({ choices: [{ message: { content: '半句话' }, finish_reason: 'length' }] }),
    Response.json({ choices: [{ message: { content: ' ' } }] }),
    Response.json({ choices: [{ message: { content: '{"emotion":"shy"' } }] })
  ]
  t.mock.method(globalThis, 'fetch', async () => responses.shift())
  const ask = () => chat(cfg, memory, '你是谁')
  assert.equal((await ask()).speech, '我是莫妮卡。')
  assert.equal((await ask()).emotion, 'shy')
  await assert.rejects(ask(), /截断/)
  await assert.rejects(ask(), /没有返回正文/)
  await assert.rejects(ask(), /JSON/)
})
test('错误信息不包含服务器响应和密钥、支持取消、拒绝缺失配置', async t => {
  const { cfg } = await local(t)
  await assert.rejects(request(cfg.llm, '/invalid', {}, 1000, () => {}), err =>
    /401/.test(err.message) && !/do-not-expose|test-dialogue/.test(err.message))
  await assert.rejects(request(cfg.llm, '/invalid', {}, 1000, () => {}, AbortSignal.abort()), /取消/)
  await assert.rejects(transcribe(config({}), Buffer.of(1)), /STT/)
  await assert.rejects(synthesize(config({ TTS_PROVIDER: 'api' }), { emotion: 'sad', intensity: 1 }), /TTS/)
  assert.ok(config({ LLM_BASE_URL: 'http://notlocal.invalid/v1', LLM_API_KEY: 'test', LLM_MODEL: 'test' }).llm.issue)
})
test('暂停取消在途请求，忽略迟到的结果，恢复后故障清除旧画面', async t => {
  let finish, signal, count = 0
  const errors = []
  const watch = new Watcher({ vision: {}, interval: 10000 }, err => { if (err) errors.push(err) },
    async () => ++count, async (_, n, cancel) => {
      if (n === 1) { signal = cancel; return new Promise(resolve => { finish = resolve }) }
      if (n === 2) return { scene: '新画面' }
      throw Error('unavailable')
    })
  t.after(() => watch.set(false))
  watch.set(true)
  await watch.tick()
  assert.equal(count, 1)
  watch.set(false)
  assert.ok(signal.aborted)
  finish({ scene: '旧画面' })
  await watch.tick()
  assert.equal(watch.current(), null)
  assert.equal(count, 1)
  watch.set(true)
  await new Promise(resolve => setImmediate(resolve))
  assert.deepEqual(watch.current(), { scene: '新画面' })
  await watch.tick()
  assert.equal(errors.length, 1)
  assert.equal(watch.current(), null)
})
test('配置缺失不调用截图，敏感片段脱敏，情绪影响发音', () => {
  const w = new Watcher(config({}), () => {}, () => assert.fail())
  w.set(true)
  assert.equal(w.enabled, false)
  assert.doesNotMatch(redact('验证码 123456\n13812345678\nAPI_KEY=mock'), /123|mock/)
  const api = config({}).tts
  const happy = prosody(api, { emotion: 'happy', intensity: 1 })
  const sad = prosody(api, { emotion: 'sad', intensity: 1 })
  assert.ok(happy.speed > sad.speed && happy.pitch > sad.pitch)
})
