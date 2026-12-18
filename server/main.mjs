import { spawn } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { config } from './quota.mjs'
import { service } from './service.mjs'

const exe = fileURLToPath(new URL('../widget/bin/QuotaWidget.exe', import.meta.url))
let active

// 宿主命令可能传入临时选项。已安装时以配置文件的开关和端口为准。
function disabled(port) {
  try {
    const { plugins } = JSON.parse(readFileSync(join(config, 'plugins.json'), 'utf8'))
    const entry = plugins.find(p => /(^|[\\/])magpie-quota-widget(?:@[^/]+)?[\\/]?$/.test(p.spec))
    return entry && (entry.off || Number(entry.options?.port ?? 3511) !== port)
  } catch { return false }
}

export function start(value, hosted = false) {
  const port = Number(value)
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw Error('服务端口无效')
  if (active || (hosted && disabled(port))) return active
  let child, watch, retry, message = '未启动'
  function launch() {
    if (child) return
    // 只管理自己创建的子进程，独立启动的窗口由用户从托盘退出。
    child = spawn(exe, [String(process.pid)], { windowsHide: true, stdio: 'ignore' })
    child.unref()
    message = '运行中'
    child.once('error', () => { message = '启动失败，请先编译悬浮窗' })
    child.once('close', code => {
      child = null
      if (code === 2) message = '已有独立窗口，请先从托盘退出'
      else if (code !== -2) message = code ? '窗口已退出' : '未启动'
    })
  }
  function stop() {
    child?.kill()
    message = '未启动'
  }
  const server = service(port, { launch, stop, status: () => message })
  active = server
  server.on('listening', () => {
    launch()
    if (hosted) {
      server.unref()
      watch = setInterval(() => { if (disabled(port)) server.close() }, 10000)
      watch.unref()
    } else console.log('额度悬浮窗设置 http://127.0.0.1:' + port)
  })
  // 插件重载时等待上一宿主释放端口，避免同时拉起多个窗口。
  let attempts = 0
  function listen() { server.listen(port, '127.0.0.1') }
  server.on('error', error => {
    if (hosted && error.code === 'EADDRINUSE' && ++attempts < 10) {
      retry = setTimeout(listen, 1000)
      retry.unref()
    } else {
      active = null
      console.error('额度悬浮窗服务启动失败，请检查端口', port)
      if (!hosted) process.exitCode = 1
    }
  })
  server.on('close', () => {
    clearTimeout(retry)
    clearInterval(watch)
    stop()
    active = null
  })
  listen()
  return server
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) start(3511)
