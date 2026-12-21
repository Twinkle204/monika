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
function safeText(text, cfg) {
  if (typeof text !== 'string' || !text.trim()) return false
  // Check across line breaks too, before allowing a multiline translation to be read.
  const normalized = text.normalize('NFKC').replace(/[\r\n\t]/g, '')
  return !/[{}<>\x00-\x1f]|https?:|www\.|\[隐私\]|パスワード|暗証番号|認証コード|電話番号|住所|秘密鍵|APIキー/i.test(normalized) &&
    redact(text, cfg) === text && redact(normalized, cfg) === normalized
}
function japanese(value, cfg) {
  if (!safeText(value, cfg)) return ''
  const text = value.trim().replace(/[\r\n\t]+/g, ' ')
  return text.length <= 180 && /[ぁ-ゖァ-ヺ]/u.test(text) ? text : ''
}
module.exports = { redact, japanese, safeText }
