import { test } from 'node:test';
import assert from 'node:assert/strict';
import { planTask } from '../sync-stock.mjs';

const task = (from, target) => ({ fromQuantity: from, targetQuantity: target });

test('removes the owed difference, never more than is listed', () => {
  assert.deepEqual(planTask(task(3, 1), 3), { action: 'remove', amount: 2, expected: 1, reason: '2 weghalen (3 → 1)' });
  // Cardmarket heeft er intussen zelf al een verkocht: toch maar 2 weghalen, en niet meer dan er staat.
  assert.equal(planTask(task(3, 1), 2).expected, 0);
  assert.equal(planTask(task(3, 0), 1).amount, 1);
  assert.equal(planTask(task(2, 0), 0).action, 'done');
});

test('a missing article is fine when it had to go, otherwise a failure', () => {
  assert.equal(planTask(task(1, 0), null).action, 'done');
  assert.equal(planTask(task(3, 2), null).action, 'fail');
});

test('adds back after a cancellation and does nothing without a difference', () => {
  assert.deepEqual(planTask(task(1, 2), 1), { action: 'add', amount: 1, expected: 2, reason: '1 bijzetten (1 → 2)' });
  assert.equal(planTask(task(2, 2), 2).action, 'done');
});
