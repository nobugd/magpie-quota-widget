import { start } from './server/main.mjs'

export default {
  id: 'magpie-quota-widget',
  server(input, options = {}) {
    // 直接随插件宿主运行，避免另起常驻 Node 服务占住端口。
    start(options.port ?? 3511, true)
    return {}
  }
}
