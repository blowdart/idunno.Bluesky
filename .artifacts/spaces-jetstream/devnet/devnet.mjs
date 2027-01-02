// Starts a local PLC directory and reference PDS, creates two disposable test
// accounts, and publishes their DIDs and generated passwords to /shared.
import { randomBytes } from 'node:crypto'
import { mkdir, rename, writeFile } from 'node:fs/promises'
import { TestNetworkNoAppView } from './dist/index.js'
import { AtpAgent } from '@atproto/api'

const plcPort = Number(process.env.PLC_PORT ?? 2582)
const pdsPort = Number(process.env.PDS_PORT ?? 2583)

const network = await TestNetworkNoAppView.create({
  plc: { port: plcPort },
  pds: { port: pdsPort, hostname: 'localhost' },
})

console.log(`PLC ${network.plc.url}`)
console.log(`PDS ${network.pds.url}`)

async function createAccount(name) {
  const password = randomBytes(18).toString('base64url')
  const agent = new AtpAgent({ service: network.pds.url })
  const res = await agent.createAccount({
    handle: `${name}.test`,
    email: `${name}@example.invalid`,
    password,
  })
  console.log(`Created ${name}.test as ${res.data.did}`)
  return { did: res.data.did, handle: `${name}.test`, password }
}

const accounts = {
  alice: await createAccount('alice'),
  bob: await createAccount('bob'),
}

await mkdir('/shared', { recursive: true })
await writeFile('/shared/accounts.tmp', JSON.stringify(accounts), { mode: 0o644 })
await rename('/shared/accounts.tmp', '/shared/accounts.json')

console.log('devnet ready')

const shutdown = async () => {
  await network.close()
  process.exit(0)
}
process.on('SIGTERM', shutdown)
process.on('SIGINT', shutdown)
