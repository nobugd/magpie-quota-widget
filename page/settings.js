const $ = selector => document.querySelector(selector)
const note = $('[role=status]')
const slider = $('#opacity')
let hidden = new Set()

async function request(path, body) {
  const response = await fetch(path, {
    method: body ? 'POST' : 'GET',
    headers: { 'x-qw-token': $('meta[name=token]').content, 'Content-Type': 'application/json' },
    body: JSON.stringify(body)
  })
  const data = await response.json()
  if (!response.ok) throw Error(data)
  return data
}

slider.oninput = () => { $('output').textContent = slider.value + '%' }
async function load() {
  const state = await request('./api/state')
  $('#status').textContent = state.status
  slider.value = state.settings.opacity * 100
  slider.oninput()
  hidden = new Set(state.settings.hidden)
  const list = $('#accounts')
  list.textContent = state.accounts === null ? '网关离线' : state.accounts.length ? '' : '暂无额度窗口'
  for (const account of state.accounts ?? []) {
    const box = document.createElement('input')
    box.type = 'checkbox'
    box.checked = !hidden.has(account.pin)
    // 保留暂时离线或本轮没有返回的账号选择。
    box.onchange = () => box.checked ? hidden.delete(account.pin) : hidden.add(account.pin)
    const label = document.createElement('label')
    label.append(box, account.name)
    list.append(label)
  }
  $('#save').disabled = false
}

function report(error) { note.textContent = error instanceof TypeError ? '服务连接失败' : error.message }
for (const action of ['start', 'stop']) {
  $('#' + action).onclick = async () => {
    try {
      await request('./control/' + action, {})
      setTimeout(async () => {
        try { $('#status').textContent = (await request('./api/state')).status }
        catch (error) { report(error) }
      }, 900)
    } catch (error) { report(error) }
  }
}
$('#save').onclick = async () => {
  try {
    await request('./api/settings', { opacity: slider.value / 100, hidden: [...hidden] })
    note.textContent = '已保存，下次刷新生效'
  } catch (error) { report(error) }
}
load().catch(report)
