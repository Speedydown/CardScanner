// Client voor de verkoopwachtrij van de CardScanner-server (/api/queue).

export class ServerError extends Error {
  constructor(message) {
    super(message);
    this.name = 'ServerError';
  }
}

export class QueueApi {
  constructor(baseUrl, { timeoutMs = 15_000 } = {}) {
    this.baseUrl = String(baseUrl).replace(/\/+$/, '');
    this.timeoutMs = timeoutMs;
  }

  /** GET /api/queue?status=&game= → { items, totalQuantity, totalValue }. */
  list({ status = 'Queued', game } = {}) {
    const query = new URLSearchParams({ status });
    if (game) {
      query.set('game', game);
    }

    return this.#request('GET', `/api/queue?${query}`);
  }

  /** POST /api/queue/{id}/posted. */
  markPosted(id) {
    return this.#request('POST', `/api/queue/${id}/posted`);
  }

  /** POST /api/queue/{id}/failed met { reason }. */
  markFailed(id, reason) {
    return this.#request('POST', `/api/queue/${id}/failed`, { reason });
  }

  /** GET /api/cardmarket/tasks?status= → open aanpassingen voor bestaande Cardmarket-advertenties. */
  listTasks(status = 'Open') {
    return this.#request('GET', `/api/cardmarket/tasks?status=${encodeURIComponent(status)}`);
  }

  /** POST /api/cardmarket/tasks/{id}/done. */
  taskDone(id) {
    return this.#request('POST', `/api/cardmarket/tasks/${id}/done`);
  }

  /** POST /api/cardmarket/tasks/{id}/failed met { reason }. */
  taskFailed(id, reason) {
    return this.#request('POST', `/api/cardmarket/tasks/${id}/failed`, { reason });
  }

  async #request(method, path, body) {
    const url = this.baseUrl + path;
    let response;
    try {
      response = await fetch(url, {
        method,
        headers: body === undefined ? { Accept: 'application/json' } : { Accept: 'application/json', 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: AbortSignal.timeout(this.timeoutMs),
      });
    } catch (error) {
      throw new ServerError(`De server ${this.baseUrl} is niet bereikbaar (${method} ${path}: ${error.cause?.code ?? error.message}).`);
    }

    const text = await response.text();
    if (!response.ok) {
      let detail = text;
      try {
        const problem = JSON.parse(text);
        detail = problem.detail ?? problem.title ?? text;
      } catch {
        // geen problem details
      }
      throw new ServerError(`${method} ${path} gaf HTTP ${response.status}: ${detail}`.trim());
    }

    return text ? JSON.parse(text) : undefined;
  }
}
