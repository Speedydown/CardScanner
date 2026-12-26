// Nepservers voor de tests: een CardScanner-queue en een "Edge" met /json en een minimale
// WebSocket (alleen tekstframes), zodat cdp.mjs en post-queue.mjs zonder browser te testen zijn.

import { createHash } from 'node:crypto';
import { createServer } from 'node:http';

function listen(server) {
  return new Promise((resolve) => server.listen(0, '127.0.0.1', () => resolve(server.address().port)));
}

function close(server) {
  server.closeAllConnections?.();
  return new Promise((resolve) => server.close(() => resolve()));
}

/** Laat een handler dit teruggeven om de WebSocket te verbreken (Edge-tab gesloten). */
export const DISCONNECT = Symbol('disconnect');

/** Een vrije poort waar (meteen daarna) niets op luistert. */
export async function unusedPort() {
  const server = createServer();
  const port = await listen(server);
  await close(server);
  return port;
}

/** Nep-CardScanner-server: GET /api/queue, POST /api/queue/{id}/posted|failed. */
export async function startQueueServer(items, { failPosted = false } = {}) {
  const requests = [];
  const server = createServer(async (req, res) => {
    let body = '';
    for await (const chunk of req) {
      body += chunk;
    }
    requests.push({ method: req.method, url: req.url, body: body ? JSON.parse(body) : undefined });

    const url = new URL(req.url, 'http://localhost');
    const send = (status, value) => {
      res.writeHead(status, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify(value));
    };

    if (req.method === 'GET' && url.pathname === '/api/queue') {
      const game = url.searchParams.get('game');
      const status = url.searchParams.get('status');
      const list = items.filter((i) => (!game || i.game === game) && (!status || i.status === status));
      send(200, { items: list, totalQuantity: list.reduce((s, i) => s + i.quantity, 0), totalValue: 0 });
      return;
    }

    const m = url.pathname.match(/^\/api\/queue\/(\d+)\/(posted|failed)$/);
    if (req.method === 'POST' && m) {
      const item = items.find((i) => i.id === Number(m[1]));
      if (failPosted && m[2] === 'posted') {
        send(500, { title: 'Internal Server Error', detail: 'database weg' });
        return;
      }
      if (!item) {
        send(404, { title: 'Not Found', detail: `Queue-item ${m[1]} bestaat niet.` });
        return;
      }
      item.status = m[2] === 'posted' ? 'Posted' : 'Failed';
      send(200, item);
      return;
    }

    send(404, { title: 'Not Found' });
  });

  const port = await listen(server);
  return { url: `http://127.0.0.1:${port}`, requests, items, close: () => close(server) };
}

function encodeFrame(text) {
  const payload = Buffer.from(text, 'utf8');
  let header;
  if (payload.length < 126) {
    header = Buffer.from([0x81, payload.length]);
  } else if (payload.length < 65536) {
    header = Buffer.alloc(4);
    header[0] = 0x81;
    header[1] = 126;
    header.writeUInt16BE(payload.length, 2);
  } else {
    header = Buffer.alloc(10);
    header[0] = 0x81;
    header[1] = 127;
    header.writeBigUInt64BE(BigInt(payload.length), 2);
  }
  return Buffer.concat([header, payload]);
}

/** Haal complete frames uit de buffer; geeft { frames: [{opcode, text}], rest }. */
function decodeFrames(buffer) {
  const frames = [];
  let offset = 0;
  while (buffer.length - offset >= 2) {
    const opcode = buffer[offset] & 0x0f;
    const masked = (buffer[offset + 1] & 0x80) !== 0;
    let length = buffer[offset + 1] & 0x7f;
    let pos = offset + 2;
    if (length === 126) {
      if (buffer.length < pos + 2) break;
      length = buffer.readUInt16BE(pos);
      pos += 2;
    } else if (length === 127) {
      if (buffer.length < pos + 8) break;
      length = Number(buffer.readBigUInt64BE(pos));
      pos += 8;
    }
    const maskLength = masked ? 4 : 0;
    if (buffer.length < pos + maskLength + length) break;
    const mask = masked ? buffer.subarray(pos, pos + 4) : undefined;
    pos += maskLength;
    const payload = Buffer.from(buffer.subarray(pos, pos + length));
    if (mask) {
      for (let i = 0; i < payload.length; i++) payload[i] ^= mask[i % 4];
    }
    frames.push({ opcode, text: payload.toString('utf8') });
    offset = pos + length;
  }
  return { frames, rest: buffer.subarray(offset) };
}

/**
 * Nep-Edge. `handlers` krijgt per pageCall-naam (uit het /*cm:naam*\/-commentaar) het argument en geeft de
 * waarde terug; een handler die gooit, wordt een exception in de pagina. Page.navigate antwoordt {}.
 */
export async function startFakeEdge({ tabUrl = 'https://www.cardmarket.com/en/Magic', handlers = {} } = {}) {
  const calls = [];
  const sockets = new Set();
  let current;
  const server = createServer((req, res) => {
    if (req.url === '/json' || req.url === '/json/list') {
      const port = server.address().port;
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify([
        { id: 'bg', type: 'service_worker', url: 'https://www.cardmarket.com/sw.js' },
        { id: 'other', type: 'page', url: 'https://example.com/', webSocketDebuggerUrl: `ws://127.0.0.1:${port}/devtools/page/other` },
        { id: 'cm', type: 'page', url: tabUrl, webSocketDebuggerUrl: `ws://127.0.0.1:${port}/devtools/page/cm` },
      ]));
      return;
    }
    res.writeHead(404);
    res.end();
  });

  server.on('upgrade', (req, socket) => {
    const accept = createHash('sha1')
      .update(req.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11')
      .digest('base64');
    socket.write(
      'HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n' +
      `Sec-WebSocket-Accept: ${accept}\r\n\r\n`,
    );
    sockets.add(socket);
    socket.on('close', () => sockets.delete(socket));
    socket.on('error', () => {});

    let buffer = Buffer.alloc(0);
    socket.on('data', async (chunk) => {
      const decoded = decodeFrames(Buffer.concat([buffer, chunk]));
      buffer = decoded.rest;
      for (const frame of decoded.frames) {
        if (frame.opcode === 8) {
          socket.end(Buffer.from([0x88, 0]));
          continue;
        }
        if (frame.opcode !== 1) continue;
        const message = JSON.parse(frame.text);
        current = socket;
        const reply = await respond(message);
        socket.write(encodeFrame(JSON.stringify({ id: message.id, ...reply })));
      }
    });
  });

  async function respond({ method, params }) {
    if (method === 'Page.navigate') {
      calls.push({ name: 'Page.navigate', arg: params.url });
      return { result: { frameId: 'cm', loaderId: 'l1' } };
    }

    if (method !== 'Runtime.evaluate') {
      return { error: { code: -32601, message: `'${method}' wasn't found` } };
    }

    const name = params.expression.match(/^\/\*cm:(\w+)\*\//)?.[1];
    if (!name) {
      // Gewone expressie (bv. in de cdp-test): uitrekenen.
      try {
        return { result: { result: { type: 'object', value: Function(`return (${params.expression})`)() } } };
      } catch (error) {
        return { result: { result: { type: 'object' }, exceptionDetails: { text: 'Uncaught', exception: { description: String(error) } } } };
      }
    }

    const arg = JSON.parse(params.expression.match(/\/\*arg\*\/([\s\S]*)\/\*\/arg\*\//)[1]);
    calls.push({ name, arg });
    const handler = handlers[name] ?? defaultHandlers[name];
    if (!handler) {
      return { result: { result: { type: 'object' }, exceptionDetails: { text: `geen handler voor ${name}` } } };
    }

    try {
      const value = await handler(arg, calls);
      if (value === DISCONNECT) {
        current.destroy();
        return {};
      }
      return { result: { result: { type: 'object', value } } };
    } catch (error) {
      return { result: { result: { type: 'object' }, exceptionDetails: { text: 'Uncaught', exception: { description: String(error) } } } };
    }
  }

  const port = await listen(server);
  return {
    port,
    calls,
    async close() {
      for (const s of sockets) s.destroy();
      await close(server);
    },
  };
}

const defaultHandlers = {
  markPage: () => true,
  pageReady: () => 'https://www.cardmarket.com/en/Magic/Products/Singles/Magic-2010/Lightning-Bolt',
  loginState: () => ({ url: 'https://www.cardmarket.com/en/Magic', loggedIn: true, evidence: 'uitloglink gevonden' }),
};
