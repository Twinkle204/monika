'use strict'

const emotions = ['neutral', 'happy', 'shy', 'worried', 'sad', 'surprised', 'thinking']
const calm = { emotion: 'neutral', intensity: 0, fadeSeconds: 0 }
const acknowledgement = /^(嗯+|好呀?|我在听|继续)[，, 。！!]*(我在听|你继续)?[呢呀啊。！! ]*$/
const relieved = /好多了|别担心|(?:不再|不|没那么)(?:难过|累|紧张|焦虑|害怕|伤心)了?/

function situation(text) {
  if (relieved.test(text)) return 'serious'
  if (/好累|累了|疲惫|好辛苦|焦虑|害怕|担心|紧张/.test(text)) return 'worried'
  if (/难过|低落|伤心|好烦|不开心|面试没过|考试没过|失落|好沮丧/.test(text)) return 'sad'
  if (/认真一点|说正事|别闹|换个话题|帮我|怎么做|分析一下|解释一下|代码|报错|教程|解题/.test(text)) return 'serious'
  if (/^你(?:今天|也)?(?:真的?|太|好|很|真是)?可爱[啊呀啦了！!。 ]*$|^你好棒[啊呀！!。 ]*$/.test(text)) return 'shy'
  return ''
}

function current(state, seconds, now) {
  if (!state || !seconds || !emotions.includes(state.emotion) || state.at > now) return calm
  const fadeSeconds = seconds - (now - state.at) / 1000
  const intensity = state.intensity * fadeSeconds / seconds
  return intensity >= .14 && intensity <= 1 ? { emotion: state.emotion, intensity, fadeSeconds } : calm
}

// Explicit changes of subject take precedence. A neutral turn carries only part of the previous expression.
function respond(previous, text, reply, seconds) {
  let { emotion, intensity } = reply
  const cue = situation(text)
  if (cue === 'serious') {
    if (['happy', 'shy', 'surprised'].includes(emotion)) emotion = 'neutral'
  } else if (cue) {
    emotion = cue
    intensity = Math.max(.55, intensity)
  } else if (seconds && previous.intensity) {
    if (acknowledgement.test(text)) emotion = 'neutral'
    if (emotion === 'neutral' && previous.intensity * .62 >= .14) {
      emotion = previous.emotion
      intensity = previous.intensity * .62
    } else if (emotion === previous.emotion) {
      intensity = .75 * intensity + .25 * previous.intensity
    }
  }
  return { emotion, intensity, fadeSeconds: emotion === 'thinking' ? 15 : seconds || 15 }
}

function stage(state) {
  if (state?.days >= 7 && state.total >= 14) return '熟悉'
  if (state?.days >= 3 && state.total >= 6) return '渐熟'
  return '初识'
}

function hints(memory, cfg, text) {
  if (cfg.private || !cfg.emotion?.online) return {}
  const tone = { 初识: '稍显拘谨，温柔有礼', 渐熟: '自然放松，语气亲切', 熟悉: '自在亲切，合适时可以轻声打趣' }
  const cue = situation(text)
  const mood = cue === 'serious' ? 'neutral' : cue || memory.feeling.emotion
  const serious = cue === 'serious' || mood === 'worried' || mood === 'sad'
  return { 相处语气: serious ? '认真倾听，不打趣' : tone[stage(memory.bond)], 情绪参考: mood }
}

// Keep only counts and a short-lived expression. Use the existing recent turns for duplicate detection.
function advance(state, history, text, pose, now, day) {
  const nextDay = !state || day > state.day
  const normalize = s => s.toLowerCase().replace(/[\s\p{P}]/gu, '')
  const key = normalize(text)
  const count = nextDay ? 0 : state.count
  const duplicate = history.some(h => normalize(h.user) === key)
  const credit = Number(count < 4 && !duplicate && (nextDay || day === state.day))
  const keep = !['thinking', 'neutral'].includes(pose.emotion)
  return {
    day: nextDay ? day : state.day, days: (state?.days || 0) + Number(nextDay),
    count: count + credit, total: (state?.total || 0) + credit,
    emotion: keep ? pose.emotion : 'neutral', intensity: keep ? pose.intensity : 0, at: now
  }
}

module.exports = { emotions, acknowledgement, relieved, situation, current, respond, stage, hints, advance }
