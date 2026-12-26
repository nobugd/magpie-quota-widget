import { spawn } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { homedir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const exe = fileURLToPath(new URL('./widget/bin/QuotaWidget.exe', import.meta.url))
const config = join(homedir(), '.config', 'magpie', 'plugins.json')
let child

function disabled() {
  try {
    const { plugins } = JSON.parse(readFileSync(config, 'utf8'))
    return plugins.some(p => /(^|[\\/])magpie-quota-widget(?:@[^/]+)?[\\/]?$/.test(p.spec) && p.off)
  } catch { return false }
}

export default {
  id: 'magpie-quota-widget',
  server() {
    if (child || disabled()) return {}
    // 原生窗口监视宿主 PID。插件停用时只关闭当前宿主拉起的实例。
    const instance = spawn(exe, [String(process.pid)], { windowsHide: true, stdio: 'ignore' })
    child = instance
    instance.unref()
    const watch = setInterval(() => {
      if (disabled()) instance.kill()
    }, 10000)
    watch.unref()
    instance.once('error', error => console.error('额度悬浮窗启动失败', error.message))
    instance.once('close', () => {
      clearInterval(watch)
      child = undefined
    })
    return {}
  }
}
