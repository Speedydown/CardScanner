// Queue-items zoals GET /api/queue ze teruggeeft (QueueItemDto, camelCase, enums als string).

export function magicItem(overrides = {}) {
  return {
    id: 1,
    scanId: null,
    game: 'Magic',
    idProduct: 21192,
    name: 'Lightning Bolt',
    setCode: 'M10',
    setName: 'Magic 2010',
    collectorNumber: '146',
    language: 'English',
    isFoil: true,
    isFirstEdition: false,
    isReverseHolo: false,
    condition: 'EX',
    quantity: 2,
    price: 1.5,
    comment: 'kleine kras',
    status: 'Queued',
    postedAt: null,
    error: null,
    createdAt: '2026-12-26T10:00:00Z',
    ...overrides,
  };
}

export function pokemonItem(overrides = {}) {
  return {
    id: 2,
    scanId: null,
    game: 'Pokemon',
    idProduct: 274469,
    name: 'Onix',
    setCode: 'neo1',
    setName: 'Neo Genesis',
    collectorNumber: '69/111',
    language: 'Dutch',
    isFoil: false,
    isFirstEdition: true,
    isReverseHolo: false,
    condition: 'NM',
    quantity: 1,
    price: 0.4,
    comment: null,
    status: 'Queued',
    postedAt: null,
    error: null,
    createdAt: '2026-12-26T10:05:00Z',
    ...overrides,
  };
}
