import { readFile } from 'node:fs/promises'
import { homedir } from 'node:os'
import { join } from 'node:path'

export const config = join(homedir(), '.config', 'magpie')

// 与悬浮窗一致：余额为 0 或更少的充值账户默认不出现在托盘额度页。
function zeroBalance(balance) {
  const match = String(balance ?? '').match(/-?\d[\d,]*(?:\.\d+)?/)
  return !!match && Number(match[0].replace(/,/g, '')) <= 0
}

// 设置页仅需要账号标识和名称。与 WPF 同样只读缓存，不返回邮箱或消费明细。
export async function accounts() {
  let addr = process.env.MAGPIE_ADDR
  if (!addr) {
    try {
      addr = JSON.parse(await readFile(join(config, 'gateway.json'), 'utf8')).addr
    } catch (error) {
      if (error.code !== 'ENOENT') throw error
    }
  }
  const url = new URL('http://' + (addr ?? '127.0.0.1:3425'))
  if (!['127.0.0.1', 'localhost'].includes(url.hostname)) throw Error('仅支持本机网关')
  const response = await fetch('http://127.0.0.1:' + (url.port || 80) + '/v1/magpie/quotas?kept=1',
    { redirect: 'error', signal: AbortSignal.timeout(3000) })
  if (!response.ok) throw Error('网关读取失败')
  const { data } = await response.json()
  // 托盘额度页的顺序与隐藏项由 Magpie 自己的设置在管理，这里只读这两项。
  let settings = {}
  try {
    settings = JSON.parse(await readFile(join(config, 'settings.json'), 'utf8'))
  } catch (error) {
    if (error.code !== 'ENOENT') throw error
  }
  const order = Array.isArray(settings.usageOrder) ? settings.usageOrder : []
  const hidden = new Set(Array.isArray(settings.panelUsageHidden) ? settings.panelUsageHidden : [])
  const rank = account => {
    const index = order.indexOf(account.provider)
    return index < 0 ? order.length : index
  }
  return data
    .map((account, index) => ({ account, index }))
    .filter(({ account }) => account.pin
      && (account.windows?.length || account.balance)
      && !hidden.has(account.provider)
      && (account.windows?.length || !zeroBalance(account.balance)))
    .sort((a, b) => rank(a.account) - rank(b.account) || a.index - b.index)
    .map(({ account }) => ({ pin: account.pin, name: (account.name || account.provider) + ' · ' + account.pin.slice(-4) }))
}
