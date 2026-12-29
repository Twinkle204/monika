'use strict'
const test = require('node:test')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const { root } = require('../services/config.cjs')
const { loadPro } = require('../services/pro.cjs')
const { braidTone } = require('../services/braids.cjs')

test('编发材质保留深色发绳，中间色匹配两侧上发束', () => {
  for (const side of ['R', 'L']) {
    const lut = braidTone(side)
    assert.equal(lut.length, 768)
    assert.ok(lut.slice(0, 121*3).every(n => n === 0))
    const target = side === 'R' ? [238,186,137] : [232,179,135]
    for (const sample of [[228,174,110], [240,186,119]]) {
      assert.ok(sample.every((v,k) => Math.abs(v+lut[sample[0]*3+k]-target[k]) <= 5))
    }
  }
})

const assets = path.join(root, 'assets')
test('Pro 转头时发束末端与辫根的相对位移在桌宠默认尺寸下小于一像素', {
  skip: !fs.existsSync(path.join(assets,'models/MonicaPro/MonicaPro_transbrow.model3.json')) && '需要本机 Pro 模型'
}, async t => {
  const rig = await loadPro(assets)
  t.after(() => rig.close())
  const unpack = text => {
    const bytes = Buffer.from(text,'base64')
    return new Float32Array(bytes.buffer, bytes.byteOffset, bytes.length / 4)
  }
  const rest = unpack(rig.model.rest)
  function anchor(role, x) {
    const mesh = rig.model.meshes.find(m => m.role === role)
    let best = Infinity, index
    for (let k = mesh.offset+1; k < mesh.offset+1+mesh.uv.length; k+=2) {
      const dist = Math.hypot(rest[k]-x,rest[k+1]-1004)
      if (dist < best) { best = dist; index = k }
    }
    assert.ok(best < 6)
    return index
  }
  const joints = ['R','L'].map(side => ['side_hair_', 'ponytail_'].map(
    layer => anchor(layer+side, side === 'R' ? 379 : 718)))
  const pose = Array(20).fill(0)
  pose[7] = pose[8] = 1
  let travel = 0
  for (let i=0; i<=120; i++) {
    pose[0] = 30*Math.sin(.096*i)
    pose[1] = 30*Math.sin(.154*i)
    pose[2] = 16*Math.sin(.09*i)
    pose[3] = .18*pose[0]
    const frame = unpack(rig.update(pose, i*1000/30))
    for (const [a,b] of joints) {
      const dx = frame[a]-rest[a]-frame[b]+rest[b]
      const dy = frame[a+1]-rest[a+1]-frame[b+1]+rest[b+1]
      assert.ok(Math.hypot(dx,dy)*272/1600 < 1)
      travel = Math.max(travel,Math.abs(frame[b]-rest[b]))
    }
  }
  assert.ok(travel > 10)
})
