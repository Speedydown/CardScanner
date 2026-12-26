// Raw Chrome DevTools Protocol naar de Edge met het eigen Cardmarket-profiel.
// Zonder dependencies: de ingebouwde fetch (voor /json) en WebSocket (Node 22+).
//
// Alles wat met Cardmarket praat, draait via Runtime.evaluate IN de cardmarket.com-tab
// (fetch() in de pagina), zodat cookies, Cloudflare en CSRF vanzelf goed gaan.

export const DEFAULT_CDP_HOST = '127.0.0.1';
export const DEFAULT_CDP_PORT = 9334;

/** Edge draait niet (of niet met de debug-poort), of er is geen bruikbare cardmarket.com-tab. */
export class EdgeNotRunningError extends Error {
  constructor(message) {
    super(message);
    this.name = 'EdgeNotRunningError';
  }
}

/** Een exception in de pagina tijdens Runtime.evaluate. */
export class PageError extends Error {
  constructor(message) {
    super(message);
    this.name = 'PageError';
  }
}

/** De verbinding met de tab is weggevallen; verder posten heeft geen zin. */
export class CdpDisconnectedError extends Error {
  constructor(message) {
    super(message);
    this.name = 'CdpDisconnectedError';
  }
}

const START_HINT =
  'Start Edge met start-edge.ps1 (of: msedge.exe --user-data-dir="%LOCALAPPDATA%\\CardmarketBrowser" ' +
  '--remote-debugging-port=9334 https://www.cardmarket.com) en log in op Cardmarket.';

/** De targets (tabs) van de browser via http://host:port/json. */
export async function listTargets({ host = DEFAULT_CDP_HOST, port = DEFAULT_CDP_PORT } = {}) {
  const url = `http://${host}:${port}/json`;
  let response;
  try {
    response = await fetch(url, { signal: AbortSignal.timeout(3000) });
  } catch (error) {
    throw new EdgeNotRunningError(
      `Edge is niet bereikbaar op ${url} (${error.cause?.code ?? error.message}). ${START_HINT}`,
    );
  }

  if (!response.ok) {
    throw new EdgeNotRunningError(`${url} gaf HTTP ${response.status}; is dit wel Edge met --remote-debugging-port? ${START_HINT}`);
  }

  return response.json();
}

/**
 * Is dit een pagina op https://www.cardmarket.com? Alleen die origin: de fetch()-requests in de pagina
 * gaan naar www.cardmarket.com, en vanaf een ander subdomein blokkeert CORS ze.
 */
export function isCardmarketUrl(url) {
  try {
    const { protocol, hostname } = new URL(url);
    return protocol === 'https:' && hostname === 'www.cardmarket.com';
  } catch {
    return false;
  }
}

/** De eerste www.cardmarket.com-tab (type page), of undefined. */
export function findCardmarketTab(targets) {
  return targets.find((t) => t.type === 'page' && isCardmarketUrl(t.url));
}

/** Eén WebSocket-sessie met een tab. */
export class CdpSession {
  #ws;
  #nextId = 1;
  #pending = new Map();
  #closed = false;

  constructor(ws) {
    this.#ws = ws;
    ws.addEventListener('message', (event) => this.#onMessage(event));
    ws.addEventListener('close', () => this.#fail(new CdpDisconnectedError('De verbinding met de Edge-tab is gesloten.')));
    ws.addEventListener('error', () => this.#fail(new CdpDisconnectedError('Fout in de verbinding met de Edge-tab.')));
  }

  /** Verbind met de webSocketDebuggerUrl van een tab. */
  static connect(webSocketUrl, { timeoutMs = 5000 } = {}) {
    return new Promise((resolve, reject) => {
      const ws = new WebSocket(webSocketUrl);
      const timer = setTimeout(() => {
        ws.close();
        reject(new EdgeNotRunningError(`Geen verbinding met ${webSocketUrl} binnen ${timeoutMs} ms.`));
      }, timeoutMs);
      ws.addEventListener('open', () => {
        clearTimeout(timer);
        resolve(new CdpSession(ws));
      }, { once: true });
      ws.addEventListener('error', () => {
        clearTimeout(timer);
        reject(new EdgeNotRunningError(`Kan niet verbinden met ${webSocketUrl}. Staat DevTools open op die tab? Sluit die dan.`));
      }, { once: true });
    });
  }

  /** Stuur een CDP-commando en wacht op het antwoord. */
  send(method, params = {}, { timeoutMs = 60_000 } = {}) {
    if (this.#closed) {
      return Promise.reject(new CdpDisconnectedError('De verbinding met de Edge-tab is gesloten.'));
    }

    const id = this.#nextId++;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.#pending.delete(id);
        reject(new Error(`CDP ${method} gaf geen antwoord binnen ${timeoutMs} ms.`));
      }, timeoutMs);
      this.#pending.set(id, { resolve, reject, timer, method });
      this.#ws.send(JSON.stringify({ id, method, params }));
    });
  }

  /**
   * Voer een expressie uit in de pagina (awaitPromise + returnByValue) en geef de waarde terug.
   * Een exception in de pagina wordt een Error met de beschrijving uit de pagina.
   */
  async evaluate(expression, { timeoutMs = 60_000 } = {}) {
    const response = await this.send('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true,
      userGesture: true,
    }, { timeoutMs });

    if (response.exceptionDetails) {
      const details = response.exceptionDetails;
      throw new PageError(`Fout in de pagina: ${details.exception?.description ?? details.text ?? 'onbekend'}`);
    }

    return response.result?.value;
  }

  close() {
    this.#closed = true;
    this.#ws.close();
  }

  #onMessage(event) {
    let message;
    try {
      message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString('utf8'));
    } catch {
      return;
    }

    const pending = message.id === undefined ? undefined : this.#pending.get(message.id);
    if (!pending) {
      return; // event of antwoord na een time-out
    }

    this.#pending.delete(message.id);
    clearTimeout(pending.timer);
    if (message.error) {
      pending.reject(new Error(`CDP ${pending.method}: ${message.error.message ?? JSON.stringify(message.error)}`));
    } else {
      pending.resolve(message.result ?? {});
    }
  }

  #fail(error) {
    this.#closed = true;
    for (const { reject, timer } of this.#pending.values()) {
      clearTimeout(timer);
      reject(error);
    }
    this.#pending.clear();
  }
}

/** Zoek de cardmarket.com-tab en verbind ermee. Gooit EdgeNotRunningError met een duidelijke melding. */
export async function connectToCardmarket({ host = DEFAULT_CDP_HOST, port = DEFAULT_CDP_PORT } = {}) {
  const targets = await listTargets({ host, port });
  const tab = findCardmarketTab(targets);
  if (!tab) {
    throw new EdgeNotRunningError(
      `Edge draait op poort ${port}, maar er is geen tab met https://www.cardmarket.com open. ` +
      'Open Cardmarket in die Edge en log in.',
    );
  }

  if (!tab.webSocketDebuggerUrl) {
    throw new EdgeNotRunningError(
      `De Cardmarket-tab (${tab.url}) heeft geen webSocketDebuggerUrl; waarschijnlijk staat DevTools al open. Sluit DevTools.`,
    );
  }

  const session = await CdpSession.connect(tab.webSocketDebuggerUrl);
  return { session, tab };
}
