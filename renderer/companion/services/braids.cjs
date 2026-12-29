'use strict'

// Red-channel landmarks from the two side locks, in straight (unpremultiplied) RGB.
// Leave the dark ties and outlines alone. Each entry gives an additive RGB correction.
function braidTone(side) {
  const stops = [[0,0,0,0], [120,0,0,0], [163,7,6,16], [184,2,2,20], [211,4,5,23],
    [228,7,8,25], [240,-2,0,20], [247,-5,-3,18], [255,0,0,10]]
  const result = []
  for (let j = 1; j < stops.length; j++) {
    const a = stops[j-1], b = stops[j]
    for (let r = a[0]; r < b[0] + (j === stops.length-1 ? 1 : 0); r++) {
      for (let k = 1; k <= 3; k++) {
        const shade = side === 'L' ? [0, 4, 5, 2][k] * Math.max(0, Math.min(1, (r-120)/80)) : 0
        result.push(Math.round(a[k] + (b[k]-a[k]) * (r-a[0])/(b[0]-a[0]) - shade))
      }
    }
  }
  return result
}
module.exports = { braidTone }
