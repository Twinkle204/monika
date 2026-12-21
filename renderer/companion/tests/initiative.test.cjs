'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const os = require('node:os')
const path = require('node:path')
const { config } = require('../services/config.cjs')
const { Settings } = require('../services/settings.cjs')
const { Initiative, quiet } = require('../services/initiative.cjs')
const { messages } = require('../services/dialogue.cjs')

const model = { LLM_BASE_URL:'https://example.com/v1', LLM_MODEL:'test', LLM_API_KEY:'mock-key' }
const voice = { TTS_PROVIDER:'api', TTS_BASE_URL:'https://example.com/v1', TTS_MODEL:'voice', TTS_VOICE:'test', TTS_API_KEY:'fake-voice' }
const minute = 60000
const reply = speech => Response.json({ choices:[{ message:{ content:speech } }] })

function fixture(t, env = {}, start = new Date(2026,11,17,10)) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-company-'))
  t.after(() => fs.rmSync(dir,{recursive:true,force:true}))
  const cfg = config({ TTS_PROVIDER:'off', ...env })
  let now = start.getTime()
  const events = []
  const memory = { name: () => '小林', data: { history: [{ user:'旧对话',speech:'旧回答' }] },
    recall: () => ['不喝咖啡','喜欢红茶','第三条偏好'].map(text => ({kind:'profile',text})).concat({kind:'event',text:'旧事件'}) }
  const create = () => new Initiative(dir,cfg,memory,(event,value,id)=>events.push({event,value,id}),()=>now)
  const bot = create()
  async function advance(minutes, available = true, muted = false, target = bot) {
    for (let i=0; i<minutes; i++) { now += minute; await target.tick(available, muted, 42) }
  }
  return { bot, dir, cfg, memory, create, events, advance, jump:n=>{ now+=n*minute }, received:event=>events.filter(e=>e.event===event) }
}

test('主动交流默认 30 分钟、每天 8 次，设置校验、保存与重新加载', t => {
  const {dir,cfg} = fixture(t)
  assert.deepEqual(cfg.proactive,{enabled:true,voice:true,minutes:30,limit:8,start:'22:00',end:'08:00'})
  const settings = new Settings(dir,{})
  for (const bad of [{ PROACTIVE_DAILY_LIMIT:'0' },{ PROACTIVE_MINUTES:'4' },{ QUIET_START:'25:00' },
    { QUIET_END:'8:00' },{ PROACTIVE_VOICE:'no' }]) assert.throws(()=>settings.save(bad))
  settings.save({ PROACTIVE_VOICE:'false', PROACTIVE_MINUTES:'45', QUIET_END:'09:15' })
  const saved = config(new Settings(dir,{}).env).proactive
  assert.equal(saved.voice,false)
  assert.equal(saved.minutes,45)
  assert.equal(saved.end,'09:15')
  assert.equal(config({ QUIET_END:'bad' }).proactive.enabled,false)
})

test('跨午夜和同日免打扰含起点不含终点，时间相等取消定时', () => {
  const check = (start,end,h,m=0) => quiet({start,end},new Date(2026,11,17,h,m))
  assert.equal(check('22:00','08:00',21,59),false)
  assert.equal(check('22:00','08:00',22),true)
  assert.equal(check('22:00','08:00',7,59),true)
  assert.equal(check('22:00','08:00',8),false)
  assert.equal(check('12:00','13:30',13),true)
  assert.equal(check('08:00','08:00',8),false)
})

test('空闲才触发，连续计时不重复，限额在重启后继续有效，次日归零', async t => {
  const {advance,received,create,bot} = fixture(t, { PROACTIVE_DAILY_LIMIT:'2' }, new Date(2026,11,17,20))
  await advance(29)
  assert.equal(received('greeting').length,0)
  await advance(1)
  assert.equal(received('greeting').length,1)
  await bot.tick(true,false,42)
  assert.equal(received('greeting').length,1)
  const restart=create()
  await advance(80,true,false,restart)
  assert.equal(received('greeting').length,2)
  assert.equal(received('company').at(-1).value.state,'今日已满')
  await advance(610,true,false,restart)
  assert.equal(received('greeting').length,2)
  assert.equal(restart.record.count,0)
  await advance(30,true,false,restart)
  assert.equal(received('greeting').length,3)
})

test('隐藏、打字、手动暂停、无痕、关闭、休眠都不会发起后台请求', async t => {
  const net = t.mock.method(globalThis,'fetch',async()=>reply('你好'))
  for (const option of [{PRIVATE_MODE:'true'},{PROACTIVE_ENABLED:'false'}]) {
    const {advance,events} = fixture(t,{...model,...option})
    await advance(90)
    assert.ok(events.every(e=>e.event==='company'))
  }
  const {advance,create,bot,jump} = fixture(t,model)
  await advance(60,false)
  await advance(29)
  jump(60)
  await advance(1)
  bot.pause(true)
  const next=create()
  await advance(60,true,false,next)
  assert.equal(net.mock.callCount(),0)
  assert.equal(next.record.paused,true)
  next.pause(false)
  await advance(30,true,false,next)
  assert.equal(net.mock.callCount(),1)
})

test('主动请求最多两条偏好，不传旧对话、事件或屏幕，回复可以承接一次且十分钟过期', async t => {
  const {bot,advance,received,memory,cfg} = fixture(t,model)
  const calls = []
  t.mock.method(globalThis,'fetch',async (_,init)=>{calls.push(init.body);return reply(JSON.stringify({speech:'一起喝杯茶吗？',speech_ja:'お茶にしませんか？'}))})
  await advance(30)
  assert.match(calls[0],/小林.*不喝咖啡.*喜欢红茶/)
  assert.doesNotMatch(calls[0],/第三条偏好|旧对话|旧回答|旧事件|image_url|情绪参考|相处语气/)
  assert.equal(received('greeting')[0].value.speech,'一起喝杯茶吗？')
  const greeting=bot.take()
  assert.equal(greeting,'一起喝杯茶吗？')
  assert.equal(bot.take(),'')
  const follow=messages(memory,cfg,'好呀',null,greeting)
  assert.deepEqual(follow.map(m=>m.role),['system','user'])
  assert.equal(JSON.parse(follow.at(-1).content).上次问候,greeting)
  assert.doesNotMatch(JSON.stringify(messages(memory,{...cfg,private:true},'好呀',null,greeting)),/一起喝杯茶吗/)
  await advance(40)
  assert.equal(bot.take(),'')
  assert.doesNotMatch(fs.readFileSync(bot.file,'utf8'),/小林|喝杯茶|红茶/)
})

test('全局静音和单独关闭问候朗读均保留气泡，打开时只合成一次', async t => {
  let spoken=0
  t.mock.method(globalThis,'fetch',async(url,init)=>{
    if (url.endsWith('/chat/completions')) return reply(JSON.stringify({speech:'休息片刻吧。',speech_ja:'少し休みましょう。'}))
    assert.equal(JSON.parse(init.body).input,'休息片刻吧。')
    spoken++
    const wav=Buffer.alloc(48)
    wav.write('RIFF'); wav.write('WAVEfmt ',8); wav.writeUInt32LE(16000,24); wav.writeUInt16LE(1,20); wav.writeUInt16LE(2,32)
    return new Response(wav)
  })
  for (const [on,muted] of [['false',false],['true',true],['true',false]]) {
    const {advance,received}=fixture(t,{...model,...voice,PROACTIVE_VOICE:on})
    await advance(30,true,muted)
    assert.equal(received('greeting').length,1)
    assert.equal(received('greetingAudio').length,Number(on==='true'&&!muted))
  }
  assert.equal(spoken,1)
})

test('在线问候缺日文时使用成对的本地问候，只消耗一次请求和一次配额', async t=>{
  const {advance,received,bot}=fixture(t,model)
  const net=t.mock.method(globalThis,'fetch',async()=>reply('只有中文的问候'))
  await advance(30)
  assert.equal(net.mock.callCount(),1)
  assert.equal(bot.record.count,1)
  assert.equal(bot.fallback,true)
  const [{value}]=received('greeting')
  assert.match(value.speech,/泡杯茶/)
  assert.match(value.speech_ja,/お茶/)
})

test('生成中开启免打扰会取消请求，迟到结果不弹窗也不朗读', async t => {
  const {bot,advance,received}=fixture(t,{...model,...voice})
  let complete,signal
  t.mock.method(globalThis,'fetch',(_,init)=>new Promise(resolve=>{complete=resolve;signal=init.signal}))
  await advance(29)
  const call=advance(1)
  assert.ok(signal)
  bot.pause(true)
  assert.equal(signal.aborted,true)
  complete(reply('过期问候'))
  await call
  assert.equal(received('greeting').length,0)
  assert.equal(received('greetingAudio').length,0)
  assert.equal(bot.record.count,1)
})

test('接口失败只回退一次本地短句，计数文件损坏时暂停且不覆盖', async t => {
  const {bot,create,advance,received}=fixture(t,model)
  const net=t.mock.method(globalThis,'fetch',async()=>{throw Error()})
  await advance(30)
  assert.equal(received('greeting').length,1)
  fs.writeFileSync(bot.file,'{')
  const broken=create()
  await advance(90,true,false,broken)
  assert.equal(net.mock.callCount(),1)
  assert.equal(fs.readFileSync(bot.file,'utf8'),'{')
  assert.ok(broken.error)
})
