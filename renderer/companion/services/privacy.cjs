'use strict'

// Apply to user content, never to credentials used to authenticate an API call.
function redact(text, cfg) {
  for (const api of [cfg?.llm, cfg?.vision, cfg?.stt, cfg?.tts]) {
    if (api?.key?.length >= 6) text = text.replaceAll(api.key, '［隐私］')
  }
  return text.replace(/(?:密码|口令|验证码|身份证|住址|姓名|电话|密钥|password|token|api[ _-]?key|authorization|secret)[^\n]*/gi, '［隐私］')
    .replace(/[\w.+-]+@[\w.-]+|\d[\d -]{5,}\d|(?:sk-|ghp_|github_pat_|Bearer )[\w.-]+/gi,
      value => /^\d{4}-\d{2}-\d{2}$/.test(value) ? value : '［隐私］')
}
module.exports = { redact }
