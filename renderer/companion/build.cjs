'use strict'
const fs = require('node:fs')
const path = require('node:path')
const { execFileSync } = require('node:child_process')

const dir = path.join(process.env.SystemRoot, 'Microsoft.NET', 'Framework64', 'v4.0.30319')
const bin = path.join(__dirname, 'bin')
fs.mkdirSync(bin, { recursive: true })
// The optional Pro model uses the locally installed Web SDK physics engine.
const core = path.resolve(__dirname, '../../assets/core')
const sdk = path.join(core, 'CubismSdkForWeb-5-r.5/CubismSdkForWeb-5-r.5/Framework/src')
const bundle = path.join(core, 'cubism-motion.js')
if (fs.existsSync(path.join(sdk, 'live2dcubismframework.ts')) && !fs.existsSync(bundle)) {
  try {
    require('esbuild').buildSync({
      stdin: { contents: `export { CubismFramework } from "sdk/live2dcubismframework"
        export { CubismUserModel } from "sdk/model/cubismusermodel"`, resolveDir: __dirname },
      alias: { sdk }, bundle: true, format: 'iife', globalName: 'CubismMotion', outfile: bundle
    })
  } catch { console.warn('未编译 Cubism 物理模块，仍可使用旧版模型') }
}
function compile(name, target, refs, sources) {
  const exe = path.join(bin, name + '.exe')
  const files = sources.map(src => path.join(__dirname, src))
  if (fs.existsSync(exe) && [...files, __filename].every(file => fs.statSync(file).mtimeMs <= fs.statSync(exe).mtimeMs)) return
  execFileSync(path.join(dir, 'csc.exe'), [
    '/nologo', '/codepage:65001', '/utf8output', '/reference:System.Xaml.dll', '/reference:System.Web.Extensions.dll', '/target:' + target, '/optimize+', '/out:' + exe,
    ...['WindowsBase', ...refs].map(n => '/reference:' + path.join(dir, 'WPF', n + '.dll')), ...files
  ], { stdio: 'inherit', windowsHide: true })
}
compile('monika-win', 'exe', ['UIAutomationClient', 'UIAutomationTypes'], ['windows.cs'])
compile('Monika', 'winexe', ['PresentationCore', 'PresentationFramework'], [
  'ui/Desktop.cs', 'ui/Center.cs', 'ui/Settings.cs', 'ui/Assistant.cs', 'ui/Memory.cs', 'ui/Company.cs', 'ui/Controls.cs', 'ui/Microphone.cs', 'ui/Motion.cs', 'ui/Puppet.cs', 'tests/Smoke.cs'
])
