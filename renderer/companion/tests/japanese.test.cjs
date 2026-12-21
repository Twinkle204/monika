'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const os = require('node:os')
const { DatabaseSync } = require('node:sqlite')
const { config } = require('../services/config.cjs')
const { Settings } = require('../services/settings.cjs')
const { japanese } = require('../services/privacy.cjs')
const { Conversation } = require('../services/conversation.cjs')
const { Memory } = require('../services/memory.cjs')
const { offline, messages } = require('../services/dialogue.cjs')
const { Initiative } = require('../services/initiative.cjs')
const { synthesize, transcribe } = require('../services/voice.cjs')
const local = require('../services/japanese.cjs')

const env = { TTS_PROVIDER: 'monika', LLM_MODEL:'model', LLM_API_KEY:'fake-key', LLM_BASE_URL:'https://example.org/v1' }
const hello = { speech: '欢迎回来', speech_ja: 'おかえりなさい。' }
const longReply = { speech:'天气真好，出去散散步吧。', speech_ja:
  '今日はいいお天気ですね...少しだけ外を歩きませんか？帰りにはお茶を買って、図書館で本を借りてから、静かな公園で一緒にゆっくり休みましょう。' }
function sampleWav(marker=0) {
  const b=Buffer.alloc(48)
  b.write('RIFF'); b.write('WAVEfmt ',8); b.writeUInt16LE(1,20); b.writeUInt32LE(32000,24); b.writeUInt16LE(2,32)
  b[44]=marker
  return b
}
function dir(t) {
  const d = fs.mkdtempSync(path.join(os.tmpdir(), 'monika-ja-'))
  t.after(() => fs.rmSync(d,{recursive:true,force:true}))
  return d
}
const response = r => Response.json({choices:[{message:{content:JSON.stringify(r)}}]})

// Optional local integration test. The input comes from Windows speech, never a microphone.
if (process.env.MONIKA_TEST_STT === '1') test('本机中文录音识别后能匹配简体问候与日语回复', async () => {
  const cfg = config({ STT_PROVIDER:'local', WHISPER_MODEL_DIR:'voice-local/stt-model',
    WHISPER_PYTHON:'voice-local/stt-env/Scripts/python.exe' })
  const wav = await synthesize(config({}), { speech:'我回来了。', emotion:'neutral', intensity:0 })
  const text = await transcribe(cfg, wav, assert.fail)
  assert.equal(text.replace(/[。！!.,，\s]/g,''),'我回来了')
  assert.equal(offline(text).speech_ja,'おかえりなさい。今日はどうでしたか？')
})

test('保存日语设置，日常与安慰用 Y+，开心与兴奋用 Y☆，关闭联动时固定日常', t => {
  const folder=dir(t)
  new Settings(folder,{}).save({ TTS_PROVIDER:'monika' })
  const cfg=config(new Settings(folder,{}).env)
  assert.equal(cfg.tts.provider,'monika')
  for (const text of ['我回来了','今天好累','你真可爱','你好','换个话题']) {
    const r=offline(text)
    assert.ok(japanese(r.speech_ja,cfg))
    assert.equal(local.style(cfg,r),'daily')
  }
  assert.equal(local.style(cfg,offline('成功了')),'bright')
  assert.equal(local.style(cfg,{emotion:'surprised',intensity:.9,speech:'太好了'}),'bright')
  assert.equal(local.style(cfg,{emotion:'surprised',intensity:.9,speech:'吓了我一跳'}),'daily')
  cfg.emotion.voice=false
  assert.equal(local.style(cfg,offline('成功了')),'daily')
})

test('日语语音只收到日文，不叠加音调，缺失或不安全时不发音', async t => {
  const cfg=config({...env,TTS_PITCH:'1.5'})
  const render=t.mock.method(local,'render', async(text,style)=>{
    assert.equal(text,hello.speech_ja)
    assert.equal(style,'bright')
    return sampleWav()
  })
  const data=await synthesize(cfg,{...hello,emotion:'happy',intensity:.8})
  assert.equal(data.readUInt32LE(24),32000)
  for (const speech_ja of [null,'','欢迎回来','こんにちは fake-key','認証コードは１２３４５６','こちら https://example.com','あ'.repeat(181)])
    await assert.rejects(synthesize(cfg,{...hello,speech_ja}),/日文/)
  assert.equal(render.mock.callCount(),1)
})

test('老数据库增量升级，问候不计熟悉度、不挤入模型上下文或上次话题', async t=>{
  const folder=dir(t)
  const cfg=config({...env,QUIET_START:'00:00',QUIET_END:'00:00'})
  const reload=()=>new Memory(folder,8,cfg)
  let memory=reload()
  memory.remember('旧问题','旧回答')
  const db=new DatabaseSync(memory.file)
  try { db.exec('ALTER TABLE turns DROP COLUMN speech_ja; ALTER TABLE turns DROP COLUMN greeting') }
  finally { db.close() }
  memory=reload()
  assert.equal(memory.data.history[0].speech,'旧回答')
  const sent=[]
  t.mock.method(globalThis,'fetch',async()=>response(hello))
  const bot=new Initiative(folder,cfg,memory,(name,value)=>{if(name==='greeting')sent.push(value)})
  bot.due=0
  await bot.tick(true,true,1)
  assert.equal(sent[0].speech_ja,hello.speech_ja)
  memory=reload()
  assert.equal(memory.bond,undefined)
  assert.equal(memory.lastTopic(),'旧问题')
  assert.deepEqual(memory.data.history[1],{...hello,user:'',local:true,greeting:true})
  assert.equal(JSON.stringify(messages(memory,cfg,'你好',null,bot.take())).split('欢迎回来').length,2)
  assert.ok(!JSON.stringify(messages(memory,cfg,'你好')).includes('欢迎回来'))
  memory.manage('clearHistory')
  assert.equal(reload().data.history.length,0)
})

test('一次对话请求拿到双语，重启恢复，无痕与屏幕不写入，日语异常保留中文', async t=>{
  const folder=dir(t)
  const cfg=config({...env,TTS_PROVIDER:'off',AUTO_TRANSLATE_JA:'false'})
  const reload=()=>new Memory(folder,8,cfg)
  const replies=[]
  let value=hello
  const calls=t.mock.method(globalThis,'fetch',async(_,req)=>{
    assert.match(JSON.parse(req.body).messages[0].content,/speech_ja/)
    return response(value)
  })
  const session=new Conversation((kind,r)=>{if(kind==='reply')replies.push(r)},(_,e)=>assert.fail(e))
  const send=(c,text,watcher={})=>session.run({action:'send',id:1,value:text},c,new Memory(folder,8,c),watcher)
  await send(cfg,'我回来了')
  assert.equal(calls.mock.callCount(),1)
  assert.equal(replies[0].speech_ja,hello.speech_ja)
  assert.equal(reload().data.history[0].speech_ja,hello.speech_ja)
  await send({...cfg,private:true},'私密话题')
  await send(cfg,'看看屏幕',{take:()=>({scene:'test'})})
  assert.equal(reload().data.history.length,1)
  for(const speech_ja of [undefined,'パスワードは秘密です']) {
    value={...hello,speech_ja}
    await send(cfg,'再说一遍')
    assert.equal(replies.at(-1).speech,hello.speech)
    assert.ok(!replies.at(-1).speech_ja)
    assert.ok(!reload().data.history.at(-1).speech_ja)
  }
  assert.equal(calls.mock.callCount(),5)
})

test('连续中文旧记录不充当格式示例，补译仅提交本轮中文，写入一次并只朗读日文', async t=>{
  const folder=dir(t),cfg=config({...env,USER_NAME:'小林'})
  const memory=new Memory(folder,10,cfg)
  for(let i=0;i<8;i++) memory.remember('旧问题'+i,'旧回答'+i)
  const calls=[],events=[],spoken=[]
  t.mock.method(globalThis,'fetch',async(url,req)=>{
    calls.push([url,JSON.parse(req.body)])
    if(calls.length===1) return response({speech:hello.speech,emotion:'happy',intensity:.8})
    return Response.json({choices:[{message:{content:hello.speech_ja}}]})
  })
  t.mock.method(local,'render',async(text,style)=>{spoken.push([text,style]);return sampleWav()})
  const bot=new Conversation((kind,v)=>events.push([kind,v]),(_,e)=>assert.fail(e))
  await bot.run({action:'send',value:'我刚刚进门',id:21},cfg,memory,{},'旧问候')
  await new Promise(resolve=>setImmediate(resolve))
  assert.equal(calls.length,2)
  const [[url,main],[url2,repair]]=calls
  assert.equal(url2,url)
  assert.equal(repair.model,main.model)
  assert.deepEqual(main.messages.map(m=>m.role),['system','user'])
  assert.equal(JSON.parse(main.messages[1].content).近期对话.length,8)
  assert.equal(repair.messages.length,2)
  assert.deepEqual(repair.messages[1],{role:'user',content:hello.speech})
  assert.doesNotMatch(JSON.stringify(repair),/旧问题|旧回答|旧问候|小林|进门/)
  assert.deepEqual(events.map(e=>e[0]),['question','translating','reply','idle','audio'])
  assert.equal(events[1][1],hello.speech)
  assert.equal(events[2][1].speech_ja,hello.speech_ja)
  assert.deepEqual(spoken,[[hello.speech_ja,'bright']])
  const history=new Memory(folder,10,cfg).data.history
  assert.equal(history.length,9)
  assert.equal(history.at(-1).speech_ja,hello.speech_ja)
})

test('日文换行正常显示和朗读，不放过跨行隐藏的敏感内容', async t=>{
  const cfg=config({...env,TTS_PROVIDER:'off'}),replies=[]
  const memory=new Memory(dir(t),4,cfg)
  const calls=t.mock.method(globalThis,'fetch',async()=>response({...hello,speech_ja:'おかえりなさい。\r\nお元気ですか？'}))
  const bot=new Conversation((k,v)=>{if(k==='reply')replies.push(v)},(_,e)=>assert.fail(e))
  await bot.run({action:'send',value:'晚安',id:1},cfg,memory,{})
  assert.equal(calls.mock.callCount(),1)
  assert.equal(replies[0].speech_ja,'おかえりなさい。 お元気ですか？')
  for(const ja of ['あの、認証\nコードです','どうぞ fake-\nkey','もしもし １２３４\n５６７８']) assert.equal(japanese(ja,cfg),'')
})

test('补译无法使用时保留中文、提示一次、不会反复请求或播放中文', async t=>{
  const cfg=config(env),memory=new Memory(dir(t),10,cfg)
  const events=[],warnings=[]
  let first=true
  const fetch=t.mock.method(globalThis,'fetch',async()=>{
    if(first){first=false;return response({speech:'这句保留。',speech_ja:'あ'.repeat(181)})}
    return new Response('server body',{status:429})
  })
  const bot=new Conversation((k,v)=>events.push([k,v]),(area,e)=>warnings.push([area,e.message]))
  await bot.run({action:'send',value:'来聊天',id:1},cfg,memory,{})
  assert.equal(fetch.mock.callCount(),2)
  assert.equal(warnings.length,1)
  assert.match(warnings[0][1],/429/)
  assert.doesNotMatch(warnings[0][1],/server body/)
  assert.deepEqual(events.map(e=>e[0]),['question','translating','reply','idle'])
  assert.equal(events[2][1].speech,'这句保留。')
  assert.deepEqual(memory.data.history,[{user:'来聊天',speech:'这句保留。',local:false}])
})

test('无痕、敏感、屏幕、记忆查询和禁用补译均不会触发二次请求',async t=>{
  const cfg=config(env),folder=dir(t)
  const settings=new Settings(folder,{})
  settings.save({AUTO_TRANSLATE_JA:'false'})
  assert.equal(config(new Settings(folder,{}).env).autoTranslate,false)
  let answer
  const fetch=t.mock.method(globalThis,'fetch',async()=>response(answer))
  const bot=new Conversation(kind=>assert.ok(!['translating','audio'].includes(kind)),(_,e)=>assert.fail(e))
  for(const [text,opts={},watcher={},pair={speech:'欢迎。'}] of [
    ['普通',{private:true}],['验证码是 123456'],['我叫什么名字'],['我喜欢什么'],['上次我们聊了什么'],
    ['你好',{autoTranslate:false}],['你好',{}, {enabled:true}],['看看屏幕',{}, {take:()=>({scene:'test'})}],
    ['你好',{}, {},{speech:'密码是测试'}],['你好',{}, {},{speech:'你好',speech_ja:'認証コードです'}]
  ]){
    const c={...cfg,...opts},before=fetch.mock.callCount()
    answer=pair
    await bot.run({action:'send',value:text,id:1},c,new Memory(folder,10,c),watcher)
    assert.equal(fetch.mock.callCount()-before,1)
  }
})

test('补译途中打断，迟到的译文不串到下一轮、不保存、不朗读',async t=>{
  const cfg=config({...env,TTS_PROVIDER:'off'}),memory=new Memory(dir(t),5,cfg)
  let finish,signal,begin
  const ready=new Promise(resolve=>{begin=resolve})
  const events=[]
  let n=0
  t.mock.method(globalThis,'fetch',async(_,init)=>{
    if(++n===1)return response({speech:'旧回复'})
    if(n===2)return new Promise(resolve=>{finish=resolve;signal=init.signal;begin()})
    return response(hello)
  })
  const bot=new Conversation((k,v,id)=>events.push([k,id]),(_,e)=>assert.fail(e))
  const old=bot.run({action:'send',value:'旧消息',id:1},cfg,memory,{})
  await ready
  bot.stop()
  assert.ok(signal.aborted)
  await bot.run({action:'send',value:'新消息',id:2},cfg,memory,{})
  finish(response({speech_ja:'遅れました。'}))
  await old
  assert.deepEqual(events.filter(e=>e[1]===1),[['question',1],['translating',1]])
  assert.equal(memory.data.history.length,1)
  assert.equal(memory.data.history[0].speech_ja,hello.speech_ja)
})

test('长回复按停顿分段，首段先发，后续音频依次送达，短句和试听保持完整', async t=>{
  const parts=[],audio=[]
  t.mock.method(local,'render',async text=>{
    assert.equal(audio.length,parts.length)
    parts.push(text)
    return sampleWav(parts.length)
  })
  const session=new Conversation((kind,wav,id)=>audio.push([kind,id,Buffer.from(wav,'base64')[44]]),(_,e)=>assert.fail(e))
  await session.speak(config(env),longReply,1)
  assert.equal(parts[0],'今日はいいお天気ですね...')
  assert.equal(parts.join(''),longReply.speech_ja)
  assert.deepEqual(audio,parts.map((_,i)=>['audio',1,i+1]))
  await session.speak(config(env),longReply,2,'previewAudio')
  assert.equal(parts.at(-1),longReply.speech_ja)
  assert.equal(audio.at(-1)[0],'previewAudio')
  assert.deepEqual([...local.readings(hello.speech_ja)],[hello.speech_ja])
})

test('朗读前检查整条日文，首段后打断不再合成后续内容', async t=>{
  const render=t.mock.method(local,'render',async()=>sampleWav())
  const cfg=config(env)
  await assert.rejects(synthesize(cfg,{...longReply,speech_ja:longReply.speech_ja+' fake-key'},undefined,assert.fail),/日文/)
  assert.equal(render.mock.callCount(),0)
  const events=[]
  const session=new Conversation(kind=>{events.push(kind);session.stop()},(_,e)=>assert.fail(e))
  await session.speak(cfg,longReply,7)
  assert.deepEqual(events,['audio'])
  assert.equal(render.mock.callCount(),1)
})

test('日语合成期间打断，旧音频即使迟到也不播放',async t=>{
  let done,signal
  t.mock.method(local,'render',(_,__,s)=>new Promise(resolve=>{done=resolve;signal=s}))
  const session=new Conversation(()=>assert.fail('late audio'),()=>assert.fail('late warning'))
  const task=session.speak(config(env),hello,10)
  session.stop()
  assert.ok(signal.aborted)
  done(Buffer.alloc(44))
  await task
})

test('连续打断复用同一个进程，丢弃上一轮迟到的数据和失败通知',async t=>{
  const { PassThrough } = require('node:stream')
  const child = new (require('node:events').EventEmitter)()
  const writes = []
  child.stdout = new PassThrough()
  child.stdin = new PassThrough()
  child.stdin.on('data', line => writes.push(JSON.parse(line)))
  const spawn = t.mock.method(require('node:child_process'),'spawn',()=>child)
  t.mock.method(fs,'existsSync',()=>true)
  t.after(()=>local.close())
  for (let i=0;i<2;i++) {
    const ac=new AbortController()
    const request=local.render('前の声です。','daily',ac.signal)
    ac.abort()
    await assert.rejects(request,{name:'AbortError'})
    assert.equal(writes.at(-1).cancel,writes.at(-2).id)
  }
  const last=local.render('次の声です。','bright')
  child.stdout.write(writes[0].id+':wav:b2xk\n'+writes[2].id+':error\n')
  child.stdout.write(writes.at(-1).id+':wav:bmV3\n')
  assert.equal((await last).toString(),'new')
  assert.equal(spawn.mock.callCount(),1)
})
