'use strict'
const { Notice } = require('./api.cjs')

const pad = n => String(n).padStart(2, '0')
const day = d => [d.getFullYear(), pad(d.getMonth() + 1), pad(d.getDate())].join('-')
const time = d => pad(d.getHours()) + ':' + pad(d.getMinutes())
const week = '日一二三四五六'
function when(ms) {
  const d = new Date(ms)
  return day(d) + ' 周' + week[d.getDay()] + ' ' + time(d) + (d.getSeconds() ? ':' + pad(d.getSeconds()) : '')
}
function dateAt(date, clock = '00:00') {
  const d = new Date(date + 'T' + clock + ':00')
  if (!Number.isFinite(+d) || day(d) !== date || time(d) !== clock) throw new Notice('请检查日期和时间，例如 2027-03-16 和 08:30。')
  return d
}
// Keep the original wall clock even if this occurrence was snoozed.
function next(base, rule, now) {
  const start = new Date(base)
  const d = new Date(Math.max(base, now))
  for (let i = 0; i <= 7; i++) {
    d.setHours(start.getHours(), start.getMinutes(), start.getSeconds(), start.getMilliseconds())
    const weekday = d.getDay()
    if (+d > now && (rule === 'daily' || rule === 'weekly' && weekday === start.getDay() ||
        rule === 'weekdays' && weekday >= 1 && weekday <= 5)) return +d
    d.setDate(d.getDate() + 1)
  }
  throw new Notice('请检查重复周期。')
}

function number(value) {
  if (/^\d+$/.test(value)) return Number(value)
  const digit = c => '零一二三四五六七八九'.indexOf(c === '两' ? '二' : c)
  if (value.length === 1 && value !== '十') return digit(value)
  const m = value.match(/^(.?)十(.?)$/)
  if (!m || m[1] && digit(m[1]) <= 0 || m[2] && digit(m[2]) <= 0) return NaN
  return (m[1] ? digit(m[1]) : 1) * 10 + (m[2] ? digit(m[2]) : 0)
}
function minutes(s) {
  if (/^半(?:个)?小时$/.test(s)) return 30
  const m = s.match(/^([\d一二两三四五六七八九十]+)(?:个)?(分(?:钟)?|小时)(半)?$/)
  return m ? number(m[1]) * (m[2] === '小时' ? 60 : 1) + (m[3] ? 30 : 0) : NaN
}
function schedule(text, now) {
  const s = text.replace(/\s/g, '').replace(/明早/, '明天早上').replace(/明晚/, '明天晚上')
  if (s.endsWith('后')) {
    const amount = minutes(s.slice(0,-1))
    if (Number.isInteger(amount) && amount > 0 && amount <= 525600) return { due: now + amount * 60000, rule:'once' }
  }
  const m = s.match(/^(今天|明天|后天|每天|工作日|每?周一至周五|每(?:周|星期)[一二三四五六日天]|\d{4}-\d{2}-\d{2}|(?:\d{4}年)?\d{1,2}月\d{1,2}[日号])?(凌晨|早上|上午|中午|下午|晚上)?([\d零一二两三四五六七八九十]+)(?:[:：](\d{2})|[点时](半|[\d零一二三四五六七八九十]+分?)?)$/)
  if (!m) return null
  const [, date = '', period, h, colon, part = ''] = m
  let hour = number(h)
  const minute = colon ? +colon : part === '半' ? 30 : part ? number(part.replace(/分$/, '')) : 0
  if (!Number.isInteger(hour) || !Number.isInteger(minute) || hour > 23 || minute > 59 ||
      period && hour > 12 || !period && !colon && hour > 0 && hour < 12) return null
  if (['下午','晚上'].includes(period) && hour < 12 || period === '中午' && hour <= 3) hour += 12
  if (period === '凌晨' && hour === 12) hour = 0
  let d = new Date(now), rule = 'once'
  if (/^\d/.test(date)) {
    const numeric = date.match(/^(?:(\d{4})年)?(\d+)月(\d+)[日号]$/)
    try { d = dateAt(numeric ? [numeric[1] || d.getFullYear(), pad(numeric[2]), pad(numeric[3])].join('-') : date) }
    catch { return null }
  } else if (date === '每天') rule = 'daily'
  else if (date === '工作日' || date.endsWith('至周五')) rule = 'weekdays'
  else if (date.startsWith('每')) {
    rule = 'weekly'
    const target = week.indexOf(date.slice(-1).replace('天','日'))
    d.setDate(d.getDate() + (target - d.getDay() + 7) % 7)
  } else d.setDate(d.getDate() + (date === '明天' ? 1 : date === '后天' ? 2 : 0))
  d.setHours(hour, minute, 0, 0)
  if (d.getHours() !== hour) return null
  if (rule === 'once') return +d > now ? { due:+d, rule } : null
  return { due: next(+d, rule, now), rule }
}
function command(input, now) {
  const s = input.trim().replace(/[。！!？?，,]+$/, '').replace(/^(?:请|麻烦)?(?:帮我|给我)?\s*/, '')
  if (/^(?:查看|查询|列出|打开|我)?(?:今天|今日|现在)?(?:还)?(?:有)?(?:哪些|什么)?(?:待办(?:事项)?|提醒|安排|事情|任务)(?:有哪些|是什么|列表|吗)?$/.test(s))
    return { op:'list', today:/今天|今日/.test(s), kind:s.includes('提醒')?'alarm':s.includes('待办')?'task':'' }
  if (/^(?:今天|今日)(?:总结|回顾|进度|专注了多久)$/.test(s)) return { op:'summary' }
  const focus = s.match(/^(?:开始|陪我)(专注|学习|工作|休息)(.*)$/)
  if (focus && (!focus[2] || /(?:分钟|小时|小时半)$/.test(focus[2])))
    return { op:'start', mode:focus[1], minutes:focus[2] ? minutes(focus[2]) : focus[1] === '休息' ? 5 : 25 }
  const control = s.match(/^(暂停|继续|提前结束|结束)(?:专注|学习计时|工作计时|休息)$/)
  if (control) return { op:control[1] === '暂停' ? 'pause' : control[1] === '继续' ? 'resume' : 'finish' }
  const todo = s.match(/^(?:添加|新增|新建|记一条|加个|加一个)(?:一个|一条)?待办(?:事项)?[：:\s]*(.*)$/)
  if (todo) return { op:'create', kind:'task', title:todo[1].trim() }
  if (s === '撤销' || /^(?:撤销|取消)(?:刚才|上一|刚刚)(?:的|那)?(?:一)?条?(?:提醒|待办)?$/.test(s)) return { op:'undo', last:true }
  const change = s.match(/^把(.+?)(推迟|延后|改到|改成)(.+)$/)
  if (change && /刚才|上一条|提醒/.test(change[1])) {
    const target = change[1].replace(/的?提醒$/,'')
    return { op:'move', last:/^(刚才那条|上一条|刚才)$/.test(target), target,
      ...(change[2].startsWith('改') ? schedule(change[3],now) : { delay:minutes(change[3]) }) }
  }
  const manage = s.match(/^(取消|停止|跳过一次|完成|重新打开)(提醒|待办)[：:\s]*(.*)$/)
  if (manage) return { op: ({取消:'cancel',停止:'cancel',跳过一次:'skip',完成:'done',重新打开:'reopen'})[manage[1]],
    kind:manage[2]==='待办'?'task':'alarm', target:manage[3].trim() }
  const stop = s.match(/^(取消|停止|跳过一次)(.+?)的?提醒$/)
  if (stop) return { op:stop[1] === '跳过一次' ? 'skip' : 'cancel', kind:'alarm', target:stop[2].trim() }
  if (/^(?:我|他|她|你|别|不要|不|没有|没|如果|假如|能|可以|为什么|怎么|听说|据说|比如|有人)|[“”‘’「」"'？?。！!]/.test(s)) return null
  const alarm = s.match(/^(.*?)提醒我[，,：:\s]*(.*)$/)
  if (!alarm || /不要|不必|不用|别|没|说|忘|让|需要/.test(alarm[1]) ||
      alarm[1] && !/^(?:\d|[一二两三四五六七八九十半]|今|明|后天|每|周|工作日|等|待会|稍后|早上|上午|中午|下午|晚上|凌晨)/.test(alarm[1])) return null
  let before = alarm[1].replace(/[，,\s]+$/, ''), title = alarm[2].trim()
  if (!before) {
    const prefix = title.match(/^(.+?(?:分钟后|小时后|点半|点[\d一二三四五六七八九十]+分|点|[:：]\d{2}))[，,\s]*(.*)$/)
    if (prefix) { before = prefix[1]; title = prefix[2] }
  }
  return { op:'create', kind:'alarm', title, ...schedule(before, now) }
}
module.exports = { day, time, when, dateAt, next, command }
