'use strict'

const alias = /^(?:以后|从现在开始)?(?:请)?(叫我|我叫|称呼我|我的名字是)\s*([\p{L}\d_-]{1,20}?)(?:吧|就好)?$/u
const taxi = /^(?:了|过)?(?:一?辆|一?台|一?个)?(?:出[租粗]车|网约车|滴滴|的士|车)(?:了)?$/
const preference = /^(?:我|本人)(?:平时|一直|最|很|特别|比较|更|也|非常)*(?:爱吃|爱喝|爱看|爱好是|偏好|不吃|不喝|习惯).+|^我对.+过敏$/
const taste = /^(?:现在|最近|其实)?(?:我|本人)?(?:平时|一直|最|很|特别|比较|更|也|非常|现在|已经|最近|其实|又|真的)*(?:(?:不再|不太|不怎么|没那么|不)?喜欢|讨厌)\s*(.*)$/
const followUp = /^(?:现在|最近)?(?:我)?(?:现在|已经|最近)?(?:不再|不)喜欢(?:它|这个)?了[。！!]*$/
const negative = /(?:不再|不太|不怎么|没那么|不)喜欢|讨厌|我不(?:爱|吃|喝)/
const event = /考试|面试|约好|约定|生日|毕业|入学|入职|旅行|出差|搬家|比赛|答辩|计划|纪念日|放假|开学|见面/
const question = /[?？]|[吗呢么][。！!]*$|什么|怎么|哪[个天种些]|是否|是不是|记得我|你记得|还记得/
const skip = /［隐私］|别记|不(?:用|要|想)记|不用保存|不要保存|忘掉|忘记|假如|如果|例如|比如|假设/

// Match the same object across changes in polarity, e.g. 喜欢喝红茶 / 不喜欢红茶了.
function subject(text) {
  if (question.test(text) || /[，,；;\n]/.test(text)) return null
  const object = taste.exec(text.trim())?.[1]?.replace(/[。！!啊呀]+$/, '').replace(/了$/, '').trim()
  if (!object || /^(?:它|这个|那个|这样|了|喝|吃|的|你呢)$/.test(object)) return null
  return object.replace(/^[喝吃](?=.{2})/u, '').trim()
}

function preferenceKey(text) {
  return subject(text)?.normalize('NFKC').toLowerCase() ?? null
}

function singlePreference(facts) {
  if (facts.length !== 1 || facts[0].kind !== 'profile') return null
  const topic = subject(facts[0].text)
  return topic && !/和|或者|还有|、|以及/.test(topic) ? topic : null
}

// Only direct user statements are candidates. Never mine model output or the screen.
function extract(text) {
  if (skip.test(text) || text.length > 500) return []
  const parts = text.replace(/^(?:麻烦|请)?(?:帮我)?记住[，,:：\s]*/, '')
  const result = []
  for (const [index, clause] of parts.split(/[，,。！!；;\n]/).entries()) {
    const value = clause.trim().replace(/[啊呀]$/, '')
    if (!value || question.test(value) || /^(他|她|它|朋友|同事|你|据说|听说)/.test(value)) continue
    const name = alias.exec(value)
    if (name) {
      if (name[1] === '我叫' && (taxi.test(name[2]) || /^(了|过|的|辆|个|一[辆台个份]|外卖|你|他|她)/.test(name[2]))) continue
      if (!/^(啥|去|做)/.test(name[2])) result.push({ kind: 'name', text: name[2] })
    } else if (subject(value) && (!index || /^(?:我|本人)/.test(value) || result.length)) {
      result.push({ kind: 'profile', text: /^(?:(?:不再|不)?喜欢|讨厌)/.test(value) ? '我' + value : value })
    } else if (preference.test(value)) result.push({ kind: 'profile', text: value })
    else if (event.test(value) && /^(?:我|本周|下[个周月]|[昨今明后]天|周[一二三四五六日末]|这周|上周|\d{1,4}[月年日]|约好)/.test(value))
      result.push({ kind: 'event', text: value })
  }
  if (parts !== text && parts.trim() && !result.length && !question.test(text)) result.push({ kind: 'event', text: parts.trim() })
  return result
}

const segmenter = new Intl.Segmenter('zh', { granularity: 'word' })
const generic = /^(?:什么|你们|我们|那个|这个|可以|是否|有点|知道|记住|记得|最近|之前|上次|告诉|说过|重要|事情|时候|怎么|还有|如何|今天|昨天|明天|发生|哪些|哪天|自己|已经|一下|关于|喜欢|讨厌|习惯|偏好|你好|早安|晚安|我不|我想|我要|我有)$/

function recall(entries, text) {
  const terms = new Set()
  let previous = ''
  for (const { segment, isWordLike } of segmenter.segment(text.toLowerCase())) {
    // The Chinese segmenter can split nouns such as 曲奇 into individual characters.
    const single = isWordLike && /^\p{Script=Han}$/u.test(segment)
    const term = single ? previous + segment : segment
    if (isWordLike && term.length >= 2 && !generic.test(term)) terms.add(term)
    previous = single ? segment : ''
  }
  const asksTaste = /我(?:现在|最|还)?(?:不?喜欢|讨厌)(?:喝|吃)?什么/.test(text)
  const profile = asksTaste || /我的(?:偏好|爱好|习惯|档案)/.test(text)
  const events = /(?:上次|最近|之前|记得|说过).*(?:约定|重要|事件|发生|计划)|有什么安排/.test(text)
  const matches = []
  for (const entry of entries) {
    if (entry.kind === 'name') continue
    let score = Number(entry.kind === 'event' ? events : profile)
    const value = entry.text.toLowerCase()
    if (entry.kind === 'profile') {
      if (asksTaste && negative.test(text) !== negative.test(value)) continue
      if (/喝|饮料|饮品|奶茶店|咖啡店/.test(text) && /喝|咖啡|拿铁|茶|饮料|饮品/.test(value)) score++
      if (/吃|点餐|[早午晚]餐/.test(text) && /吃|食物|忌口|过敏/.test(value)) score++
    }
    for (const term of terms) if (value.includes(term)) score += 2
    if (score) matches.push({ score, entry })
  }
  return matches.sort((a, b) => b.score - a.score).slice(0, 3).map(({ entry }) => entry)
}

module.exports = { extract, recall, preference, question, preferenceKey, singlePreference, followUp, taxi }
