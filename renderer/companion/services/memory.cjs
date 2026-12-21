'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { DatabaseSync } = require('node:sqlite')
const { Notice } = require('./api.cjs')
const { redact, japanese } = require('./privacy.cjs')
const { current, advance, stage } = require('./emotion.cjs')
const { emotionConfig } = require('./config.cjs')
const { extract, recall, preference, question, preferenceKey, singlePreference, followUp, taxi } = require('./recall.cjs')

const today = () => new Date().toLocaleDateString('sv-SE')
const kinds = ['name', 'profile', 'event']
const protectedFile = '记忆无法读取，已保护原文件。请检查 data/memory.sqlite 和旧版 memory.json。'

function insert(db, kind, text, day, source) {
  if (kind === 'name') db.exec("DELETE FROM entries WHERE kind='name'")
  const key = kind === 'profile' ? preferenceKey(text) : null
  const mode = key && source !== '手动' ? 'REPLACE' : 'IGNORE'
  db.prepare('INSERT OR ' + mode + ' INTO entries(kind,text,day,source,subject) VALUES(?,?,?,?,?)').run(kind, text, day, source, key)
}

function upgrade(db, cfg) {
  db.exec('ALTER TABLE entries ADD COLUMN subject TEXT; CREATE UNIQUE INDEX subjects ON entries(subject)')
  // An old standalone “我不喜欢了” is only recoverable from its adjacent user turn.
  const turns = db.prepare('SELECT user FROM turns ORDER BY id').all()
  // Latest date wins. Within a day the row id gives the original insertion order.
  const index = db.prepare('UPDATE OR REPLACE entries SET subject=?,text=? WHERE id=?')
  for (const row of db.prepare("SELECT id,text,source FROM entries WHERE kind='profile' ORDER BY day,id").all()) {
    let text = row.text
    if (row.source === '对话' && followUp.test(text)) {
      const i = turns.findLastIndex(t => t.user.replace(/[。！!]+$/, '') === text)
      const target = i > 0 && singlePreference(extract(redact(turns[i-1].user, cfg)))
      if (target) text = '我不喜欢' + target + '了'
    }
    const key = preferenceKey(text)
    if (key) index.run(key, text, row.id)
  }
  db.exec('PRAGMA user_version=2')
}

function repairAlias(db, cfg) {
  const name = db.prepare("SELECT text FROM entries WHERE kind='name' AND source!='手动'").get()?.text
  if (!name || !taxi.test(name) || !/^了/.test(name)) return
  db.exec("DELETE FROM entries WHERE kind='name'")
  db.prepare('UPDATE turns SET local=1 WHERE instr(speech,?)').run(name)
  // Only a prior explicit introduction in the retained user turns can restore a lost alias.
  const turns = db.prepare('SELECT user FROM turns ORDER BY id DESC').all()
  const mistake = turns.findIndex(t => t.user.includes('我叫' + name))
  if (mistake < 0) return
  for (const { user } of turns.slice(mistake + 1)) {
    const previous = extract(redact(user, cfg)).findLast(e => e.kind === 'name')
    if (previous) return insert(db, 'name', previous.text, today(), '对话')
  }
}

function initialize(db, legacy, cfg, turns) {
  db.exec(`
    CREATE TABLE entries (
      id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, text TEXT NOT NULL,
      day TEXT NOT NULL, source TEXT NOT NULL
    );
    CREATE UNIQUE INDEX one_name ON entries(kind) WHERE kind='name';
    CREATE UNIQUE INDEX profiles ON entries(text) WHERE kind='profile';
    CREATE UNIQUE INDEX events ON entries(text,day) WHERE kind='event';
    CREATE TABLE turns (id INTEGER PRIMARY KEY, user TEXT NOT NULL, speech TEXT NOT NULL, local INTEGER NOT NULL);
  `)
  upgrade(db, cfg)
  if (!fs.existsSync(legacy)) return
  const { summary, history } = JSON.parse(fs.readFileSync(legacy, 'utf8'))
  if (typeof summary !== 'string' || !Array.isArray(history) ||
      !history.every(h => typeof h?.user === 'string' && typeof h.speech === 'string')) throw Error()
  for (const { user, speech } of history.slice(-turns))
    db.prepare('INSERT INTO turns(user,speech,local) VALUES(?,?,1)').run(redact(user, cfg), redact(speech, cfg))
  for (const raw of summary.split(/\r?\n/)) {
    const line = redact(raw.trim(), cfg)
    if (!line || line.includes('［隐私］') || line.startsWith('上次话题：')) continue
    const name = /^称呼：(.+)/.exec(line)
    const fact = /^(\d{4}-\d\d-\d\d) 你说过：(.+)/.exec(line)
    const text = (name?.[1] || fact?.[2] || line).trim()
    if (!text) continue
    const day = fact?.[1] || today()
    const split = fact && extract(text)
    if (split?.length) {
      // Older summaries could repeat an obsolete alias alongside a preference.
      for (const item of split) if (item.kind !== 'name') insert(db, item.kind, item.text, day, '旧版')
    } else insert(db, name ? 'name' : fact && !preference.test(text) ? 'event' : 'profile', text, day, '旧版')
  }
}

class Memory {
  constructor(dir, turns, cfg = {}, now = Date.now) {
    this.cfg = cfg
    this.emotion = cfg.emotion || emotionConfig({})
    this.now = now
    this.file = path.join(dir, 'memory.sqlite')
    this.turns = turns
    this.data = { history: [], entries: [] }
    if (cfg.private) return
    try {
      fs.mkdirSync(dir, { recursive: true })
      const legacy = path.join(dir, 'memory.json')
      this.legacy = fs.existsSync(legacy)
      this.write(db => {
        const { user_version: version } = db.prepare('PRAGMA user_version').get()
        if (version !== 2) {
          if (!version && !db.prepare('SELECT 1 FROM sqlite_master LIMIT 1').get()) initialize(db, legacy, cfg, turns)
          else if (version === 1) upgrade(db, cfg)
          else throw Error()
          repairAlias(db, cfg)
        }
        // Additive fields keep the v0.4 reader compatible with this database.
        db.exec('CREATE TABLE IF NOT EXISTS bond (id INTEGER PRIMARY KEY CHECK(id=1), day TEXT, days INTEGER, count INTEGER, total INTEGER, emotion TEXT, intensity REAL, at INTEGER)')
        const columns = db.prepare('PRAGMA table_info(turns)').all().map(c => c.name)
        if (!columns.includes('bondDay')) db.exec('ALTER TABLE turns ADD COLUMN bondDay TEXT')
        if (!columns.includes('speech_ja')) db.exec('ALTER TABLE turns ADD COLUMN speech_ja TEXT')
        if (!columns.includes('greeting')) db.exec('ALTER TABLE turns ADD COLUMN greeting INTEGER NOT NULL DEFAULT 0')
      })
    } catch { this.readonly = true }
  }

  // Publish the new in-memory view only when the complete transaction has committed.
  write(change, reloadEntries = true) {
    if (this.cfg.private) throw new Notice('无痕模式下不访问记忆')
    if (this.readonly) throw new Notice(protectedFile)
    let db
    try {
      db = new DatabaseSync(this.file)
      db.exec('PRAGMA secure_delete=ON; BEGIN IMMEDIATE')
      change(db)
      db.prepare('DELETE FROM turns WHERE id NOT IN (SELECT id FROM turns ORDER BY id DESC LIMIT ?)').run(this.turns)
      const history = db.prepare('SELECT user,speech,local,speech_ja,greeting FROM turns ORDER BY id').all()
        .map(h => ({ user: redact(h.user, this.cfg), speech: redact(h.speech, this.cfg), local: !!h.local,
          ...(h.speech_ja ? { speech_ja: japanese(h.speech_ja, this.cfg) } : {}),
          ...(h.greeting ? { greeting: true } : {}) }))
      const entries = !reloadEntries ? this.data.entries : db.prepare("SELECT id,kind,text,day,source FROM entries ORDER BY kind='name' DESC, day DESC, id DESC").all()
        .filter(e => !e.text.includes('［隐私］') && e.text === redact(e.text, this.cfg))
      const bond = db.prepare('SELECT * FROM bond').get()
      db.exec('COMMIT')
      this.bond = bond
      this.data = { history, entries }
    } catch (e) {
      if (e instanceof Notice) throw e
      throw new Notice('无法更新本地记忆，请检查数据库、目录权限和剩余空间')
    } finally { db?.close() }
  }

  resolve(text) {
    return this.lastPreference && followUp.test(text.trim()) ? '我不喜欢' + this.lastPreference + '了' : text
  }

  get feeling() {
    return current(this.cfg.private ? null : this.bond, this.emotion.seconds, this.now())
  }

  get relationship() {
    return { ...this.feeling, stage: !this.cfg.private && this.emotion.show ? stage(this.bond) : '' }
  }

  rememberGreeting({ speech, speech_ja }) {
    if (this.cfg.private || this.readonly || redact(speech, this.cfg) !== speech || speech.includes('［隐私］')) return
    this.write(db => {
      db.prepare("INSERT INTO turns(user,speech,speech_ja,local,greeting) VALUES('',?,?,1,1)")
        .run(speech, japanese(speech_ja, this.cfg) || null)
    }, false)
  }

  remember(user, speech, screen, pose, speech_ja) {
    if (this.cfg.private || screen) { this.lastPreference = null; return }
    user = redact(user, this.cfg)
    speech = redact(speech, this.cfg)
    const facts = extract(this.resolve(user))
    this.lastPreference = null
    // Avoid passing the same memory to a later, unrelated request through the assistant's reply.
    const local = facts.length > 0 || this.recall(user).length > 0
    this.write(db => {
      let day = null
      if (pose && !user.includes('［隐私］') && !speech.includes('［隐私］') && /[\p{L}\p{N}]/u.test(user)) {
        const now = this.now()
        day = new Date(now).toLocaleDateString('sv-SE')
        const recent = db.prepare('SELECT user FROM turns WHERE bondDay=?').all(day)
        const next = advance(this.bond, recent, user, this.emotion.seconds ? pose : { emotion: 'neutral' }, now, day)
        db.prepare('INSERT OR REPLACE INTO bond VALUES(1,?,?,?,?,?,?,?)')
          .run(next.day, next.days, next.count, next.total, next.emotion, next.intensity, next.at)
      }
      const ja = user.includes('［隐私］') || speech.includes('［隐私］') ? '' : japanese(speech_ja, this.cfg)
      db.prepare('INSERT INTO turns(user,speech,local,bondDay,speech_ja) VALUES(?,?,?,?,?)').run(user, speech, Number(local), day, ja || null)
      for (const { kind, text } of facts) insert(db, kind, text, today(), '对话')
    }, facts.length > 0)
    this.lastPreference = singlePreference(facts)
    return facts.length > 0
  }

  manage(action, value = {}) {
    this.write(db => {
      if (action === 'clear') return db.exec('DELETE FROM turns; DELETE FROM entries; DELETE FROM bond')
      if (action === 'resetBond') return db.exec('DELETE FROM bond; UPDATE turns SET bondDay=NULL')
      if (action === 'clearHistory') return db.exec('DELETE FROM turns')
      const { id, kind } = value
      const old = this.data.entries.find(e => e.id === id)
      if (id && !old) throw new Notice('记忆已更新，请重新选择')
      if (action === 'remove' && !old) throw new Notice('请先选择要删除的记忆')
      if (action !== 'remove' && action !== 'save') throw new Notice('无法识别的记忆操作')
      const text = typeof value.text === 'string' ? value.text.trim() : ''
      const day = value.day || today()
      if (old) {
        if (action === 'save' && old.text === text && old.kind === kind && old.day === day) return
        // A forgotten statement must not return through recent dialogue.
        if (action === 'remove' || old.text !== text)
          db.prepare('DELETE FROM turns WHERE instr(user,?) OR instr(speech,?) OR instr(speech_ja,?)').run(old.text, old.text, old.text)
        db.prepare('DELETE FROM entries WHERE id=?').run(id)
        if (action === 'remove') return
      }
      if (!kinds.includes(kind) || !text || text.length > (kind === 'name' ? 20 : 6000) || /[\r\n\0]/.test(text))
        throw new Notice('请填写一条记忆，称呼限 20 字，其他内容限 6000 字')
      if (redact(text, this.cfg) !== text || text.includes('［隐私］')) throw new Notice('请先移除敏感信息')
      if (!/^\d{4}-\d\d-\d\d$/.test(day) || !Number.isFinite(Date.parse(day)) || new Date(day).toISOString().slice(0, 10) !== day)
        throw new Notice('记录日期请用 YYYY-MM-DD，例如 2026-12-17')
      if (kind === 'name' && db.prepare("SELECT id FROM entries WHERE kind='name'").get())
        throw new Notice('已有称呼，请选中原称呼后修改')
      insert(db, kind, text, day, '手动')
      if (!db.prepare('SELECT changes() AS n').get().n) throw new Notice('已有相同记忆')
      db.prepare('UPDATE turns SET local=1 WHERE instr(user,?) OR instr(speech,?)').run(text, text)
    })
    this.lastPreference = null
  }

  name(fallback) {
    return this.cfg.private ? '' : this.data.entries.find(e => e.kind === 'name')?.text || fallback
  }
  recall(text) {
    const resolved = this.resolve(text)
    if (resolved !== text) return this.data.entries.filter(e => e.kind === 'profile' && preferenceKey(e.text) === preferenceKey(resolved))
    return recall(this.data.entries, text)
  }
  lastTopic() { return this.data.history.findLast(h => !h.greeting && !question.test(h.user) && !h.user.includes('［隐私］'))?.user }
}
module.exports = { Memory, protectedFile }
