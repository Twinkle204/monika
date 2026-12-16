'use strict'
const fs = require('node:fs')
const path = require('node:path')
const vm = require('node:vm')
const { setImmediate } = require('node:timers/promises')
const { root } = require('./config.cjs')

// This export has four linear parameters. Sample their endpoints with Core once
// so WPF can interpolate locally without streaming the pointer or per-frame IPC.
async function loadModel(assets = path.join(root, 'assets')) {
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
  const moc = core.Moc.fromArrayBuffer(Uint8Array.from(read(refs.Moc)).buffer)
  if (!moc) throw new Error('Monica.moc3')
  let model
  try {
    model = core.Model.fromMoc(moc)
    const { drawables: d, parameters: p, canvasinfo: c } = model
    if (c.CanvasWidth !== 1100 || c.CanvasHeight !== 1600 || d.ids.length !== 9 ||
        d.vertexCounts.some(n => n !== 4) || refs.Textures.length !== 1)
      throw new Error('Unexpected Monica mesh layout')
    function frame(breath, open) {
      for (const id of ['ParamBreath', 'ParamEyeLOpen', 'ParamEyeROpen', 'ParamMouthOpenY']) {
        const n = p.ids.indexOf(id)
        if (n < 0) throw new Error(id)
        p.values[n] = id === 'ParamBreath' ? breath : open
      }
      model.update()
      return d.vertexPositions.map((vertices, i) => ({
        xy: Array.from(vertices, (v, j) => j % 2 ? c.CanvasOriginY - v * c.PixelsPerUnit :
          c.CanvasOriginX + v * c.PixelsPerUnit),
        opacity: d.opacities[i]
      }))
    }
    const poses = [frame(0, 0), frame(0, 1), frame(1, 0), frame(1, 1)]
    const order = model.getRenderOrders()
    const parts = d.ids.map((id, i) => ({
      name: names.find(item => item.Id === id).Name,
      order: order[i],
      uv: Array.from(d.vertexUvs[i], (v, j) => j % 2 ? 1 - v : v),
      frames: poses.map(pose => pose[i])
    })).sort((a, b) => a.order - b.order)
    return { atlas: refs.Textures[0], parts }
  } finally {
    model?.release()
    moc._release()
  }
}
module.exports = { loadModel }
