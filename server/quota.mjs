import { readFile } from 'node:fs/promises'
import { homedir } from 'node:os'
import { join } from 'node:path'

export const config = join(homedir(), '.config', 'magpie')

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
  return data.filter(a => a.windows?.length && a.pin)
    .map(a => ({ pin: a.pin, name: (a.name || a.provider) + ' · ' + a.pin.slice(-4) }))
}
