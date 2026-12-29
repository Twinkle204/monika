'use strict'
const fs = require('node:fs')
const path = require('node:path')
const vm = require('node:vm')
const { setImmediate } = require('node:timers/promises')
const { braidTone } = require('./braids.cjs')

const name = 'MonicaPro_transbrow'
async function loadPro(assets) {
  const dir = path.join(assets, 'models/MonicaPro')
  const read = file => fs.readFileSync(path.join(dir, file))
  const refs = JSON.parse(read(name + '.model3.json')).FileReferences
  const roles = JSON.parse(read('roles.json'))
  if (refs.Textures.length !== 4 || refs.Textures.some((file, i) =>
    file !== name + '.4096/texture_0' + i + '.png' || !fs.statSync(path.join(dir, file)).size))
    throw Error('Missing Pro texture')
  const context = vm.createContext({ TextDecoder, TextEncoder, atob, setTimeout, clearTimeout })
  const run = file => vm.runInContext(fs.readFileSync(path.join(assets, 'core', file), 'utf8'), context)
  run('live2dcubismcore.min.js')
  await setImmediate()
  run('cubism-motion.js')
  const { CubismFramework, CubismUserModel } = context.CubismMotion
  CubismFramework.startUp()
  CubismFramework.initialize(160 * 1024 * 1024)
  const actor = new CubismUserModel()
  const close = () => { actor.release(); CubismFramework.dispose() }
  try {
    actor.loadModel(Uint8Array.from(read(name + '.moc3')).buffer, true)
    const physics = read(name + '.physics3.json')
    actor.loadPhysics(Uint8Array.from(physics).buffer, physics.length)
    const model = actor.getModel(), raw = model.getModel()
    const { drawables: d, parameters: p, canvasinfo: c } = raw
    model.update()
    const order = raw.getRenderOrders()
    if (c.CanvasWidth !== 3328 || c.CanvasHeight !== 4992 || d.ids.length !== 44 ||
        d.ids.some((id,i) => !roles[id] || order[i] !== i || d.maskCounts[i] > 1))
      throw Error('Unexpected Pro rig')
    let count = 0
    const meshes = d.ids.map((id,i) => {
      const role = roles[id], offset = count
      count += 1 + d.vertexPositions[i].length
      const braid = role.startsWith('ponytail_')
      return { role, offset, page: d.textureIndices[i], mask: d.maskCounts[i] ? d.masks[i][0] : -1,
        indices: Array.from(d.indices[i]), uv: Array.from(d.vertexUvs[i], (u,j) => j % 2 ? 1-u : u),
        tone: braid ? braidTone(role.slice(-1)) : undefined }
    })
    const frame = new Float32Array(count), output = Buffer.from(frame.buffer)
    const ids = Object.fromEntries(p.ids.map((id,i) => [id.slice(5),i]))
    let then
    function update(v, now = performance.now()) {
      if (!Array.isArray(v) || v.length !== 20 || !v.every(Number.isFinite)) throw Error('Invalid Pro pose')
      const [x,y,z,bx,by,bz,breath,right,left,mouth,form,gx,gy,red,smile,brow,sad,shock,think,pat] = v
      model.loadParameters()
      const pose = { AngleX:x, AngleY:y, AngleZ:z, BodyAngleX:bx, BodyAngleY:by, BodyAngleZ:bz,
        Breath:breath, EyeROpen:right, EyeLOpen:left, EyeBallX:gx, EyeBallY:gy,
        EyeRSmile:smile, EyeLSmile:smile, MouthOpenY:Math.max(mouth, .26*shock), MouthForm:form,
        Cheek:red, BrowRY:brow+.24*think, BrowLY:brow-.15*think, BrowRAngle:-sad, BrowLAngle:-sad,
        CurlSmile:Math.max(smile,pat) }
      for (const [id,value] of Object.entries(pose)) model.setParameterValueByIndex(ids[id],value)
      if (then === undefined) actor._physics.stabilization(model)
      else actor._physics.evaluate(model, Math.min((now-then)/1000, .08))
      then = now
      model.update()
      let n = 0
      for (let i = 0; i < meshes.length; i++) {
        const xy = d.vertexPositions[i]
        frame[n++] = d.opacities[i]
        for (let j = 0; j < xy.length; j += 2) {
          frame[n++] = 550 + xy[j] * (1600/1.5)
          frame[n++] = 800 - xy[j+1] * (1600/1.5)
        }
      }
      return output.toString('base64')
    }
    const neutral = Array(20).fill(0)
    neutral[7] = neutral[8] = 1
    const rest = update(neutral, 0)
    return { model: { textures: refs.Textures, meshes, rest }, update, close }
  } catch (error) {
    close()
    throw error
  }
}

module.exports = { loadPro }
