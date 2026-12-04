// Probe.RunCase returns the state first; browser interop prefixes elapsed milliseconds.
export function probeFailed(line) {
    return /^(?:\[\d+ ms\] )?(?:Bad \||EXCEPTION\b|unknown demo\b)/.test(line);
}
