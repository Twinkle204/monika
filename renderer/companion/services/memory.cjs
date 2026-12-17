'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { Notice } = require('./api.cjs')
const { redact } = require('./privacy.cjs')

function filtered(summary, history, cfg, turns) {
  return { summary: redact(summary, cfg), history: history.slice(-turns).map(({ user, speech }) =>
    ({ user: redact(user, cfg), speech: redact(speech, cfg) })) }
}

function summary(old, input, screen, date) {
  const lines = old.split('\n').filter(Boolean)
  const name = input.match(/(?:^|[，,。！\s])(?:以后)?(?:请)?(?:叫我|我叫|称呼我|我的名字是)\s*([\p{L}\d_-]{1,20}?)(?:吧|就好)?(?=[，。！,.\s]|$)/u)
  if (!screen && name && !/什么|啥|怎么|[吗呢么]$/.test(name[1]) && !/[?？]/.test(input))
    lines.unshift('称呼：' + name[1])
  const note = input.replace(/\s+/g, ' ').slice(0, 180)
  if (!screen && !/[?？]|密码|口令|密钥|验证码|api[_ -]?key/i.test(note) &&
      /记住|记得|喜欢|讨厌|偏好|不吃|过敏|约好|约定|提醒|明天|下周|考试|面试|生日|重要|计划|正在|最近在|习惯/.test(note)) {
    lines.push(date + ' 你说过：' + note)
  }
  const alias = lines.find(x => x.startsWith('称呼：'))
  const facts = [...new Set(lines.filter(x => !/^(称呼|上次话题)：/.test(x)))]
  const last = lines.find(x => x.startsWith('上次话题：'))
  const topic = screen ? '讨论了屏幕内容' : /密码|口令|密钥|验证码|api[_ -]?key/i.test(note) ? '私密话题' : note
  if (last && /上次|我叫什|记得我|我喜欢什么/.test(note))
    return [alias, ...facts, last].filter(Boolean).join('\n')
  return [alias, ...facts.join('\n').slice(-5500).split('\n'), '上次话题：' + date + ' ' + topic].filter(Boolean).join('\n')
}

class Memory {
  constructor(dir, turns, cfg = {}) {
    this.cfg = cfg
    this.file = path.join(dir, 'memory.json')
    this.turns = turns
    this.data = { summary: '', history: [] }
    this.readonly = false
    if (cfg.private || !fs.existsSync(this.file)) return
    try {
      const { summary, history } = JSON.parse(fs.readFileSync(this.file, 'utf8'))
      if (typeof summary !== 'string' || !Array.isArray(history) ||
          !history.every(h => typeof h?.user === 'string' && typeof h.speech === 'string')) throw Error()
      this.data = filtered(summary, history, cfg, turns)
    } catch { this.readonly = true }
  }
  save(summary, history = this.data.history) {
    if (this.cfg.private) throw new Notice('无痕模式下不访问记忆')
    if (this.readonly) throw new Notice('记忆文件无法读取，已保护原文件，请检查 data/memory.json')
    if (typeof summary !== 'string' || summary.length > 6000) throw new Notice('记忆摘要最多 6000 字')
    const next = filtered(summary, history, this.cfg, this.turns)
    try {
      fs.mkdirSync(path.dirname(this.file), { recursive: true })
      fs.writeFileSync(this.file + '.tmp', JSON.stringify(next, null, 2), { mode: 0o600 })
      fs.renameSync(this.file + '.tmp', this.file)
      this.data = next
    } catch { throw new Notice('无法写入本地记忆，请检查目录权限和剩余空间') }
  }
  remember(user, speech, screen) {
    if (this.cfg.private || screen) return
    user = redact(user, this.cfg)
    const date = new Date().toLocaleDateString('sv-SE')
    this.save(summary(this.data.summary, user, screen, date),
      [...this.data.history, { user, speech }].slice(-this.turns))
  }
  name(fallback) {
    return this.data.summary.match(/^称呼：(.+)$/m)?.[1]?.trim() || fallback
  }
}
module.exports = { Memory }
