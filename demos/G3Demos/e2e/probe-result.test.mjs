import { strict as assert } from 'node:assert';
import { test } from 'node:test';
import { probeFailed } from './probe-result.mjs';

test('recognizes failed probe results with and without browser timing', () => {
    for (const result of ['Bad | failed | input=x', '[17 ms] Bad | failed | input=x',
        '[4 ms] EXCEPTION InvalidOperationException: failure', 'unknown demo xyz'])
        assert.equal(probeFailed(result), true, result);
    for (const result of ['[1 ms] Good | succeeded | input=x', '[3 ms] Warn | warning | input=x',
        '[3 ms] Good | text contains Bad | input=x'])
        assert.equal(probeFailed(result), false, result);
});
