'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { DatabaseSync } = require('node:sqlite')
const { Notice } = require('./api.cjs')
const { safeText } = require('./privacy.cjs')
const { day, time, when, dateAt, next, command } = require('./commands.cjs')

const rules = ['once','daily','weekdays','weekly']
const unavailable = '助手存档不可用，请检查 data/assistant.sqlite 和目录写入权限。原文件已保留。'
const hidden = '无痕模式已暂停助手，请退出无痕后再管理安排。'
const receipt = (speech, speech_ja = '予定を確認しました。', extra = {}) =>
  ({ speech, speech_ja, localOnly:true, assistant:true, emotion:'happy', intensity:.48, ...extra })
function failed(e) {
  return e instanceof Notice ? e.message : '本机读写失败，请打开助手核对记录和磁盘权限。'
}

class Assistant {
  constructor(dir, now = Date.now) {
    this.dir = dir
    this.now = now
  }
  configure(cfg) {
    this.cfg = cfg
    this.last = null
    this.error = ''
    if (cfg.private) {
      this.close()
      this.error = hidden
      return
    }
    if (this.db) return
    try {
      fs.mkdirSync(this.dir, { recursive:true })
      this.db = new DatabaseSync(path.join(this.dir,'assistant.sqlite'))
      this.db.exec('PRAGMA busy_timeout=1000')
      if (this.db.prepare('PRAGMA quick_check').get().quick_check !== 'ok') throw Error()
      // One optional alarm per item. base preserves its cadence across snoozes.
      this.db.exec(
        'CREATE TABLE IF NOT EXISTS items (id INTEGER PRIMARY KEY AUTOINCREMENT, rev INTEGER DEFAULT 1,' +
        'kind TEXT, title TEXT, date TEXT, priority INTEGER, due INTEGER, base INTEGER, rule TEXT, done TEXT);' +
        'CREATE TABLE IF NOT EXISTS sessions (id INTEGER PRIMARY KEY AUTOINCREMENT, task INTEGER, mode TEXT,' +
        'goal INTEGER, spent INTEGER DEFAULT 0, finished INTEGER DEFAULT 0);' +
        'CREATE TABLE IF NOT EXISTS totals (date TEXT PRIMARY KEY, ms INTEGER);')
      this.focus = this.db.prepare('SELECT * FROM sessions WHERE finished=0 ORDER BY id DESC LIMIT 1').get()
      this.refresh()
    } catch {
      this.close()
      this.error = unavailable
    }
  }
  close() {
    try { this.checkpoint() } catch { this.error = unavailable }
    this.db?.close()
    this.items = []
    this.db = this.focus = this.last = this.running = this.finished = null
  }
  refresh() {
    this.items = this.db.prepare('SELECT * FROM items ORDER BY done IS NOT NULL,priority DESC,due IS NULL,due,id DESC').all()
  }
  find(id) { return this.items.find(i => i.id === id) }
  get focused() { return !!this.running && this.focus.mode !== '休息' }
  view() {
    if (!this.db) return { error:this.error || unavailable, items:[], week:[] }
    const now = this.now(), today = day(new Date(now))
    this.today = today
    this.nextDue = Infinity
    const items = this.items.map(i => {
      if (i.due > now) this.nextDue = Math.min(this.nextDue, i.due)
      const due = i.due && new Date(i.due)
      return { ...i, date:due ? day(due) : i.date, clock:due ? time(due) : '',
        when:due ? when(i.due) : i.date, pending:!!due && i.due <= now,
        today:i.done ? i.done === today : due ? day(due) <= today : !i.date || i.date <= today }
    })
    const totals = this.db.prepare('SELECT date,ms FROM totals WHERE date>=?').all(day(new Date(now - 8*86400000)))
    const week = Array.from({ length:7 }, (_,n) => {
      const d = new Date(now)
      d.setDate(d.getDate()-n)
      const date = day(d)
      return { date, ms:totals.find(t => t.date === date)?.ms || 0,
        count:items.filter(i => i.kind === 'task' && i.done === date).length }
    })
    const focus = this.focus && { ...this.focus, running:!!this.running, title:this.find(this.focus.task)?.title || '' }
    if (this.running) focus.spent += Math.max(0, Math.min(5000, now-this.stamp))
    this.focusMinute = Math.floor((this.focus?.spent || 0)/60000)
    return { items, week, focus, finished:this.finished, today, error:'' }
  }
  // Paused is the safe recovery state. Only persist elapsed, awake time.
  checkpoint() {
    if (!this.running) return
    const end = this.now(), start = this.stamp
    this.stamp = end
    if (end <= start || end - start > 10000) return
    const f = this.focus
    const elapsed = Math.min(end - start, f.goal - f.spent)
    const finished = f.spent + elapsed >= f.goal
    this.db.exec('BEGIN IMMEDIATE')
    try {
      if (f.mode !== '休息') {
        const midnight = new Date(start)
        midnight.setHours(24,0,0,0)
        const first = Math.min(+midnight - start, elapsed)
        const save = this.db.prepare('INSERT INTO totals VALUES(?,?) ON CONFLICT(date) DO UPDATE SET ms=ms+excluded.ms')
        save.run(day(new Date(start)), first)
        if (elapsed > first) save.run(day(midnight), elapsed - first)
      }
      this.db.prepare('UPDATE sessions SET spent=spent+?, finished=? WHERE id=?').run(elapsed,+finished,f.id)
      this.db.exec('COMMIT')
    } catch (e) {
      this.db.exec('ROLLBACK')
      this.running = false
      throw e
    }
    f.spent += elapsed
    if (finished) this.endFocus()
  }
  endFocus() {
    const f = this.focus
    this.finished = { mode:f.mode, task:f.task, id:f.id, spent:f.spent }
    this.focus = null
    this.running = false
  }
  tick() {
    if (!this.db) return false
    const now = this.now()
    const moved = now < this.seen || now - this.seen > 10000
    this.seen = now
    const running = this.running
    if (running && (now - this.stamp >= 5000 || now < this.stamp || now - this.stamp >= this.focus.goal - this.focus.spent))
      this.checkpoint()
    return running !== this.running || this.today !== day(new Date(now)) || now >= this.nextDue || moved ||
      !!this.running && Math.floor(this.focus.spent/60000) !== this.focusMinute
  }
  focusAction(a) {
    const { op } = a
    if (op === 'dismiss') {
      this.finished = null
      return receipt('已收起。')
    }
    if (op === 'start') {
      if (this.focus) throw new Notice('已有计时，请先继续或结束上一段。')
      if (!Number.isInteger(a.minutes) || a.minutes < 1 || a.minutes > 480 ||
          !['学习','工作','专注','休息'].includes(a.mode)) throw new Notice('请填写 1 到 480 分钟。')
      const item = this.find(a.id)
      if (a.id && (!item || item.done || item.kind !== 'task')) throw new Notice('请选择未完成的待办。')
      const goal = a.minutes * 60000
      const task = item?.id || null
      const { lastInsertRowid:id } = this.db.prepare('INSERT INTO sessions(task,mode,goal) VALUES(?,?,?)').run(task,a.mode,goal)
      this.focus = { id, task, mode:a.mode, spent:0, goal }
      this.finished = null
      this.running = true
      this.stamp = this.now()
      return receipt(a.mode+'计时已开始，'+a.minutes+' 分钟。','タイマーを開始しました。')
    }
    const f = this.focus
    if (!f) throw new Notice('当前没有计时。')
    if (op === 'finish') {
      this.db.prepare('UPDATE sessions SET finished=1 WHERE id=?').run(f.id)
      this.endFocus()
      return receipt('这段计时已结束。','お疲れさまでした。')
    }
    this.running = op === 'resume'
    this.stamp = this.now()
    return this.running ? receipt('继续计时。','タイマーを再開しました。') : receipt('已暂停计时。','タイマーを一時停止しました。')
  }
  action(a) {
    if (!this.db) throw new Notice(this.error || unavailable)
    this.checkpoint()
    const { op } = a
    if (['start','pause','resume','finish','dismiss'].includes(op)) return this.focusAction(a)
    const now = this.now()
    if (op === 'list' || op === 'summary') {
      const { items, week } = this.view()
      const left = items.filter(i => !i.done && (!a.today || i.today) &&
        (!a.kind || (a.kind === 'alarm' ? i.due : i.kind === 'task')))
      if (op === 'summary') return receipt('今天完成 '+week[0].count+' 项待办，待完成 '+left.filter(i => i.today && i.kind === 'task').length+
        ' 项，实际专注 '+Math.floor(week[0].ms / 60000)+' 分钟。','今日の記録です。')
      return receipt(left.length ? left.slice(0,6).map(i => (i.when ? i.when+' · ' : '')+i.title).join('\n') +
        (left.length > 6 ? '\n共 '+left.length+' 项，请在助手查看。':'') : '没有符合条件的未完成安排。')
    }
    let item
    if (op !== 'create') {
      if (a.last) {
        if (!this.last) throw new Notice('无法确定刚才那条，请从助手中选择。')
        a = { ...a, ...this.last }
      }
      if (a.id) item = this.find(a.id)
      else if (a.target) {
        const matches = this.items.filter(i => i.title === a.target && (a.kind === 'task' ? i.kind === 'task' : i.due) &&
          (op === 'reopen' ? i.done : !i.done))
        if (matches.length > 1) throw new Notice('有多条同名安排，请从助手中选择。')
        item = matches[0]
      }
      if (!item || a.id && a.rev !== item.rev) throw new Notice('该安排已变更或无法确定，请到助手中选择。')
    }
    if (op === 'create' || op === 'edit') {
      const { title, kind, priority = 0, date = '', clock = '', rule = 'once' } = a
      if (typeof title !== 'string' || title.length > 100 || title && !safeText(title,this.cfg))
        throw new Notice('请使用 100 字以内、不含敏感信息的标题。')
      if (!['alarm','task'].includes(kind) || !rules.includes(rule) || ![0,1].includes(priority) || item && kind !== item.kind)
        throw new Notice('请检查事项类型、优先级与重复周期。')
      if (date) dateAt(date)
      let due = clock ? +dateAt(date,clock.padStart(5,'0')) : a.due || null
      const sameTime = item?.due && due === Math.floor(item.due/60000)*60000 && item.rule === rule
      if (sameTime) due = item.due
      if (!title || kind === 'alarm' && !due) {
        const prompt = !title && !due && kind === 'alarm' ? '什么时候、需要提醒你做什么？' :
          !title ? '想记下什么事？' : '请补充明确的未来时间，例如明早八点。'
        return receipt(prompt,'もう少し詳しく教えてください。',{ draft:{ kind,title,date:due?day(new Date(due)):date,clock:due?time(new Date(due)):'',rule } })
      }
      if (due && (!Number.isSafeInteger(due) || due <= now && !sameTime || !Number.isFinite(+new Date(due)))) throw new Notice('请选择未来的时间。')
      if (!sameTime && rule !== 'once' && (!due || rule === 'weekdays' && [0,6].includes(new Date(due).getDay())))
        throw new Notice('重复需要时间，周一至周五的首次日期请选择工作日。')
      let id
      const data = [title, date || null, priority, due, sameTime ? item.base : due, rule]
      if (item) {
        if (item.done) throw new Notice('请先重新打开已完成的事项。')
        this.db.prepare('UPDATE items SET title=?,date=?,priority=?,due=?,base=?,rule=?,rev=rev+1 WHERE id=?').run(...data,item.id)
        id = item.id
      } else {
        id = this.db.prepare('INSERT INTO items(title,date,priority,due,base,rule,kind) VALUES(?,?,?,?,?,?,?)').run(...data,kind).lastInsertRowid
      }
      this.refresh()
      this.last = { id, rev:this.find(id).rev }
      return receipt('已保存'+(kind==='task'?'待办':'提醒')+'「'+title+'」'+(due?'，'+when(due):'')+'。',
        '予定を保存しました。',item ? {} : { undo:this.last })
    }
    const { id, kind, due, base, rule } = item
    let msg
    if (op === 'delete' || op === 'undo') {
      if (op === 'undo' && item.rev !== 1) throw new Notice('已修改的安排请在助手中管理。')
      if (op === 'delete' && a.confirm !== true) throw new Notice('删除前请先确认。')
      this.db.prepare('DELETE FROM items WHERE id=?').run(id)
      msg = op === 'undo' ? '已撤销。' : '已删除。'
    } else if (op === 'cancel' && kind === 'alarm') {
      this.db.prepare("UPDATE items SET due=NULL,base=NULL,rule='once',done=?,rev=rev+1 WHERE id=?").run(day(new Date(now)),id)
      msg = '已取消提醒。'
    } else if (['done','reopen','cancel'].includes(op)) {
      if (kind !== 'task' || op === 'cancel' && a.kind === 'task') throw new Notice('请在助手中选择需要删除的待办并确认。')
      const done = op === 'cancel' ? item.done : op === 'done' ? day(new Date(now)) : null
      this.db.prepare("UPDATE items SET done=?,due=NULL,base=NULL,rule='once',rev=rev+1 WHERE id=?").run(done,id)
      if (done && this.finished?.task === id) this.finished = null
      msg = op === 'cancel' ? '已取消关联提醒。' : done ? '已完成待办，辛苦了！' : '已重新打开待办。'
    } else {
      if (!due) throw new Notice('该安排没有定时提醒。')
      let at, anchor = base, repeat = rule
      if (op === 'ack' || op === 'skip') {
        if (op === 'ack' && due > now || op === 'skip' && rule === 'once') throw new Notice('当前无法跳过或确认。')
        at = anchor = rule === 'once' ? null : next(base,rule,Math.max(now,due))
      } else if (op === 'snooze' || op === 'move') {
        if (a.due && a.due > now) {
          at = anchor = a.due
          repeat = a.rule === 'once' ? rule : a.rule
          if (repeat === 'weekdays' && [0,6].includes(new Date(at).getDay())) throw new Notice('请指定周一到周五的日期。')
        } else {
          const delay = op === 'snooze' ? 10 : a.delay
          if (!Number.isInteger(delay) || delay < 1 || delay > 1440) throw new Notice('请指定明确的时间或推迟分钟数。')
          at = Math.max(now,due) + delay * 60000
          if (rule === 'once') anchor = at
        }
      } else throw new Notice('不支持的助手操作。')
      this.db.prepare('UPDATE items SET due=?,base=?,rule=?,done=?,rev=rev+1 WHERE id=?')
        .run(at,anchor,repeat,!at && kind==='alarm' ? day(new Date(now)) : null,id)
      msg = at ? '下次提醒在 '+when(at)+'。' : '已确认提醒。'
    }
    this.refresh()
    this.last = this.find(id) ? { id,rev:this.find(id).rev } : null
    return receipt(msg,'予定を更新しました。')
  }
  handle(text) {
    const a = command(text,this.now())
    if (!a) return null
    try {
      if (text.includes('［隐私］')) throw new Notice('这条内容涉及隐私，没有保存。')
      return this.action(a)
    } catch (e) { return receipt(failed(e),'予定を変更できませんでした。',{ emotion:'neutral' }) }
  }
}
module.exports = { Assistant, failed }
