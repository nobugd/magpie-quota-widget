import { createServer } from 'node:http'
import { randomBytes, timingSafeEqual } from 'node:crypto'
import { mkdir, readFile, rename, writeFile } from 'node:fs/promises'
import { homedir } from 'node:os'
import { join } from 'node:path'
import { accounts } from './quota.mjs'

const dir = join(process.env.XDG_STATE_HOME || join(homedir(), '.local', 'state'), 'magpie-quota-widget')
const file = join(dir, 'settings.json')
const page = name => readFile(new URL('../page/' + name, import.meta.url), 'utf8')

export function service(port, widget) {
  const token = randomBytes(32).toString('hex')
  const hosts = ['localhost:' + port, '127.0.0.1:' + port]
  return createServer(async (req, res) => {
    const { host, origin } = req.headers
    const key = Buffer.from(req.headers['x-qw-token'] || '')
    const valid = key.length === token.length && timingSafeEqual(key, Buffer.from(token))
    const path = req.url
    const asset = path === '/style.css' || path === '/settings.js'
    function send(code, data, type = 'application/json') {
      res.writeHead(code, { 'Content-Type': type + '; charset=utf-8', 'Cache-Control': 'no-store',
        'Content-Security-Policy': "default-src 'self'; base-uri 'none'; form-action 'none'",
        'X-Content-Type-Options': 'nosniff', 'Cross-Origin-Resource-Policy': asset ? 'cross-origin' : 'same-origin' })
      res.end(type === 'application/json' ? JSON.stringify(data) : data)
    }
    if (!hosts.includes(host)) return send(403, '来源无效')
    // Magpie 沙箱的来源为 null。预检不携带令牌，仅允许声明的请求头，
    // 实际数据请求仍逐次校验令牌，绝不对启动页开放跨域读取。
    if (origin === 'null' && (path.startsWith('/api/') || path.startsWith('/control/'))) {
      if (req.method === 'OPTIONS' || valid) {
        res.setHeader('Access-Control-Allow-Origin', 'null')
        if (req.method === 'OPTIONS') {
          res.setHeader('Access-Control-Allow-Methods', 'GET, POST')
          res.setHeader('Access-Control-Allow-Headers', 'content-type, x-qw-token')
          return send(204, '')
        }
      } else return send(403, '令牌无效')
    } else if (origin && origin !== 'http://' + host) return send(403, '来源无效')
    try {
      if (req.method === 'GET') {
        if (path === '/health') return send(200, { name: 'magpie-quota-widget', version: '0.1.0', pid: process.pid })
        if (path === '/') return send(200, (await page('settings.html')).replace('TOKEN', token), 'text/html')
        if (path === '/settings.js') return send(200, await page('settings.js'), 'text/javascript')
        if (path === '/style.css') return send(200, await page('style.css'), 'text/css')
      }
      if (!valid) return send(403, '令牌无效，请重新加载')
      if (req.method === 'GET' && path === '/api/state') {
        let settings = { opacity: 1, hidden: [] }
        try { settings = JSON.parse(await readFile(file, 'utf8')) }
        catch (error) { if (error.code !== 'ENOENT') throw error }
        return send(200, { settings, status: widget.status(), accounts: await accounts().catch(() => null) })
      }
      if (req.method !== 'POST') return send(404, '接口不存在')
      if (req.headers['content-type']?.split(';')[0].trim().toLowerCase() !== 'application/json')
        return send(415, '仅支持 JSON')
      const chunks = []
      let size = 0
      for await (const chunk of req) {
        size += chunk.length
        if (size > 16384) return send(413, '请求过大')
        chunks.push(chunk)
      }
      let data
      try { data = JSON.parse(Buffer.concat(chunks).toString()) }
      catch { return send(400, 'JSON 格式错误') }
      if (path === '/api/settings') {
        const { opacity, hidden } = data ?? {}
        if (!Number.isFinite(opacity) || opacity < .4 || opacity > 1 ||
            !Array.isArray(hidden) || hidden.some(id => typeof id !== 'string'))
          return send(400, '透明度或账号设置无效')
        await mkdir(dir, { recursive: true })
        // 先写临时文件再替换，避免悬浮窗在刷新时读到半截 JSON。
        const temp = file + '.' + randomBytes(6).toString('hex')
        await writeFile(temp, JSON.stringify({ opacity, hidden }))
        await rename(temp, file)
      } else if (path === '/control/start') widget.launch()
      else if (path === '/control/stop') widget.stop()
      else return send(404, '接口不存在')
      send(200, '操作成功')
    } catch { send(500, '本地服务处理失败，请检查文件权限及设置') }
  })
}
