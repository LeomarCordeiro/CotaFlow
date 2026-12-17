import { createServer } from 'node:http'
import { readFile } from 'node:fs/promises'

const crl = await readFile(process.argv[2])
createServer((request, response) => {
  if (request.method !== 'GET' || request.url !== '/cotaflow.crl') {
    response.writeHead(404).end()
    return
  }
  response.writeHead(200, { 'Content-Type': 'application/pkix-crl' }).end(crl)
}).listen(16446, '127.0.0.1')
