'use strict'
const fs = require('node:fs')
const path = require('node:path')
const vm = require('node:vm')
const { setImmediate } = require('node:timers/promises')
const { root } = require('./config.cjs')

// Keep the original corner samples for the face overlays and offline fallback.
async function loadModel(assets = path.join(root, 'assets'), onNative) {
  const dir = path.join(assets, 'models/Monica')
  const read = file => fs.readFileSync(path.join(dir, file))
  if (!fs.existsSync(path.join(dir, 'Monica.model3.json'))) return null
  const refs = JSON.parse(read('Monica.model3.json')).FileReferences
  const names = JSON.parse(read(refs.DisplayInfo)).ArtMeshes
  const source = fs.readFileSync(path.join(assets, 'core/live2dcubismcore.min.js'), 'utf8')
  // Keep Emscripten's process handlers separate from the dialogue service.
  const core = vm.runInNewContext(source + '\n;Live2DCubismCore',
    { TextDecoder, TextEncoder, atob, setTimeout, clearTimeout })
  await setImmediate()
  if (onNative && fs.existsSync(path.join(dir, 'Monica-v077.moc3'))) {
    try {
      const rig = nativeRig(core, read('Monica-v077.moc3'))
      onNative(rig)
    } catch {
      console.warn('无法读取原生九轴，尝试兼容模型')
    }
  }
  // The v0.7 rig shares the original atlas, mesh IDs and display info.
  if (fs.existsSync(path.join(dir, 'Monica-v07.moc3'))) {
    try {
      return sample(core, read('Monica-v07.moc3'), names, refs, true)
    } catch {
      console.warn('无法读取 v0.7 头发绑定，尝试原版模型')
    }
  }
  return sample(core, read(refs.Moc), names, refs, false)
}

function sample(core, bytes, names, refs, hairRig) {
  const moc = core.Moc.fromArrayBuffer(Uint8Array.from(bytes).buffer)
  if (!moc) throw new Error('Monica.moc3')
  let model
  try {
    model = core.Model.fromMoc(moc)
    const { drawables: d, parameters: p, canvasinfo: c } = model
    if (c.CanvasWidth !== 1100 || c.CanvasHeight !== 1600 || d.ids.length !== 9 ||
        d.vertexCounts.some(n => n !== 4) || refs.Textures.length !== 1)
      throw new Error('Unexpected Monica mesh layout')
    function frame(breath, open, param, value) {
      for (const id of ['ParamBreath', 'ParamEyeLOpen', 'ParamEyeROpen', 'ParamMouthOpenY']) {
        const n = p.ids.indexOf(id)
        if (n < 0) throw new Error(id)
        p.values[n] = id === 'ParamBreath' ? breath : open
      }
      if (param) p.values[p.ids.indexOf(param)] = value
      model.update()
      if (param) p.values[p.ids.indexOf(param)] = 0
      return d.vertexPositions.map((vertices, i) => ({
        xy: Array.from(vertices, (v, j) => j % 2 ? c.CanvasOriginY - v * c.PixelsPerUnit :
          c.CanvasOriginX + v * c.PixelsPerUnit),
        opacity: d.opacities[i]
      }))
    }
    const poses = [frame(0, 0), frame(0, 1), frame(1, 0), frame(1, 1)]
    const order = model.getRenderOrders()
    const parts = Array.from(d.ids, (id, i) => ({
      name: names.find(item => item.Id === id).Name,
      order: order[i],
      uv: Array.from(d.vertexUvs[i], (v, j) => j % 2 ? 1 - v : v),
      frames: poses.map(pose => pose[i])
    }))
    if (hairRig) {
      const bindings = { '04_Braid_R': 'ParamHairBack', '05_Braid_L': 'ParamHairSide', '06_Ahoge': 'ParamHairFront' }
      for (const [name, param] of Object.entries(bindings)) {
        const index = parts.findIndex(item => item.name === name)
        if (!p.ids.includes(param) || index < 0) throw new Error(param)
        const part = parts[index]
        // Each strand has its own two extremes, sampled at both ends of the breath cycle.
        part.hair = [-1, 1].flatMap(value => [0, 1].map(breath => {
          const xy = frame(breath, 1, param, value)[index].xy
          const rest = part.frames[breath * 2 + 1].xy
          if (!xy.every(Number.isFinite) || !xy.some((v, i) => Math.abs(v - rest[i]) > 1))
            throw new Error(param)
          return xy
        }))
      }
    }
    return { atlas: refs.Textures[0], parts: parts.sort((a, b) => a.order - b.order) }
  } finally {
    model?.release()
    moc._release()
  }
}
// Keep this order in sync with Motion.Parameters(). Inputs are local pose
// values only. The editor's angle ranges are independent of apparent degrees.
const channels = [
  'AngleX', 'AngleY', 'AngleZ', 'BodyAngleX', 'BodyAngleY', 'BodyAngleZ',
  'WaistX', 'WaistY', 'WaistZ', 'Breath', 'EyeROpen', 'EyeLOpen',
  'MouthOpenY', 'MouthForm', 'EyeBallX', 'EyeBallY', 'HairBack', 'HairSide', 'HairFront'
]

function nativeRig(core, bytes) {
  const moc = core.Moc.fromArrayBuffer(Uint8Array.from(bytes).buffer)
  if (!moc) throw new Error('Monica-v077.moc3')
  let model
  function close() {
    model?.release()
    moc._release()
  }
  try {
    model = core.Model.fromMoc(moc)
    const { drawables: d, parameters: p, canvasinfo: c } = model
    const inputs = channels.map(name => p.ids.indexOf('Param' + name))
    const ids = ['Art00_HairBacking', 'ArtMesh7', 'ArtMesh6', 'ArtMesh5', 'ArtMesh4',
      'ArtMesh3', 'ArtMesh2', 'ArtMesh1', 'ArtMesh0', 'ArtMesh', 'Art10_Ear_R', 'Art11_Ear_L']
    const dims = [[6, 8], [16, 24], [8, 10], [38, 48], [6, 12], [6, 12],
      [8, 10], [6, 4], [8, 6], [8, 6], [2, 18], [2, 18]]
    if (inputs.includes(-1) || d.ids.length !== ids.length || c.CanvasWidth !== 1100 || c.CanvasHeight !== 1600)
      throw new Error('Unexpected native model')
    const order = ids.map(id => d.ids.indexOf(id))
    let count = 0
    const meshes = order.map((index, layer) => {
      const [cols, rows] = dims[layer]
      const n = (cols + 1) * (rows + 1) * (layer >= 10 ? 4 : 1)
      if (index < 0 || d.vertexCounts[index] !== n || d.textureIndices[index] !== 0 ||
          d.indices[index].some(i => i >= n)) throw new Error(ids[layer])
      const offset = count
      count += 1 + n * 2
      return { cols, rows, offset, indices: Array.from(d.indices[index]),
        uv: Array.from(d.vertexUvs[index], (x, i) => i % 2 ? 1 - x : x) }
    })
    const frame = new Float32Array(count)
    const buffer = Buffer.from(frame.buffer)
    function update(values) {
      if (!Array.isArray(values) || values.length !== inputs.length || !values.every(Number.isFinite))
        throw new Error('Invalid pose')
      for (let i = 0; i < inputs.length; i++) {
        const j = inputs[i]
        p.values[j] = Math.max(p.minimumValues[j], Math.min(p.maximumValues[j], values[i]))
      }
      model.update()
      let n = 0
      for (const j of order) {
        frame[n++] = d.opacities[j]
        const xy = d.vertexPositions[j]
        for (let k = 0; k < xy.length; k += 2) {
          frame[n++] = c.CanvasOriginX + xy[k] * c.PixelsPerUnit
          frame[n++] = c.CanvasOriginY - xy[k+1] * c.PixelsPerUnit
        }
      }
      return buffer.toString('base64')
    }
    const rest = update(inputs.map(j => p.defaultValues[j]))
    return { meshes, rest, update, close }
  } catch (error) {
    close()
    throw error
  }
}
module.exports = { loadModel }
