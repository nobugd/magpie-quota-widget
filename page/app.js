// 浏览器中的 Magpie Web 通过自己的代理提供服务，桌面宿主才直接跳到环回地址。
async function openSettings() {
  let url = 'http://127.0.0.1:3511/'
  const bridge = window.magpie
  try {
    await bridge.ready
    if (bridge.service) {
      url = bridge.service
    } else {
      const port = Number((await bridge.options.get())?.port ?? 3511)
      if (Number.isInteger(port) && port > 0 && port <= 65535) url = 'http://127.0.0.1:' + port + '/'
    }
  } catch { /* 旧宿主缺少桥方法时使用默认地址。 */ }
  document.querySelector('#open').href = url
  location.replace(url)
}
openSettings()
