import test from 'node:test';
import assert from 'node:assert/strict';
import { hexToHsv, hsvToHex, normalizeHexInput } from '../src/color.js';

test('normalizeHexInput accepts #RRGGBB and #RRGGBBAA', () => {
  assert.equal(normalizeHexInput('#24e6ff'), '#24E6FF');
  assert.equal(normalizeHexInput('24e6ff'), '#24E6FF');
  assert.equal(normalizeHexInput('#24e6ff80'), '#24E6FF80');
  assert.equal(normalizeHexInput('  #abc  '), null);
});

test('normalizeHexInput rejects invalid hex', () => {
  for (const value of ['', '#12', '#GGGGGG', 'red', '#12345', '#1234567', '#123456789', '#abc']) {
    assert.equal(normalizeHexInput(value), null);
  }
});

test('hexToHsv and hsvToHex round-trip opaque colors', () => {
  const samples = ['#000000', '#FFFFFF', '#FF0000', '#00FF00', '#0000FF', '#24E6FF', '#D938FF', '#FF2E9E'];
  for (const hex of samples) {
    const hsv = hexToHsv(hex);
    assert.ok(hsv);
    assert.equal(hsvToHex(hsv.h, hsv.s, hsv.v), hex);
  }
});

test('hexToHsv exposes alpha when present', () => {
  const hsv = hexToHsv('#24E6FF80');
  assert.ok(hsv);
  assert.equal(hsv.a, 128 / 255);
  assert.equal(hsvToHex(hsv.h, hsv.s, hsv.v), '#24E6FF');
});

test('hsvToHex clamps out-of-range channels', () => {
  assert.equal(hsvToHex(-30, -1, 2), '#FFFFFF');
  assert.equal(hsvToHex(999, 2, -1), '#000000');
});

test('hexToHsv returns null for invalid input', () => {
  assert.equal(hexToHsv('nope'), null);
  assert.equal(hexToHsv('#12345'), null);
});
