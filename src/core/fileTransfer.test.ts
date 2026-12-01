import { describe, expect, it } from 'vitest';
import { hasTransferModifier, readTransferSource, referenceDropEffect, transferOperation } from './fileTransfer';
describe('file transfer intent', () => {
  it('bare drops add a shortcut reference; file operations require a modifier', () => {
    expect(hasTransferModifier({ altKey: false, shiftKey: false })).toBe(false);
    expect(hasTransferModifier({ altKey: false, shiftKey: false, ctrlKey: true })).toBe(true);
    expect(hasTransferModifier({ altKey: true, shiftKey: false })).toBe(true);
    expect(hasTransferModifier({ altKey: false, shiftKey: true })).toBe(true);
  });
  it('maps Ctrl to copy, Shift to move, Alt to link', () => {
    expect(transferOperation({ altKey: false, shiftKey: false, ctrlKey: true })).toBe('copy');
    expect(transferOperation({ altKey: false, shiftKey: true, ctrlKey: true })).toBe('move');
    expect(transferOperation({ altKey: true, shiftKey: true })).toBe('link');
  });
  it('reference drops show link unless the source mask forbids it', () => {
    expect(referenceDropEffect('copy')).toBe('copy');
    expect(referenceDropEffect('copyMove')).toBe('copy');
    expect(referenceDropEffect('copyLink')).toBe('link');
    expect(referenceDropEffect('all')).toBe('link');
    expect(referenceDropEffect('uninitialized')).toBe('link');
  });
  it('only extracts saved IDs, never caller paths', () => {
    expect(readTransferSource('{"projectId":"p","itemId":"i","path":"C:/bad"}', false)).toEqual({projectId:'p',itemId:'i'});
    expect(readTransferSource('{"projectId":"p","itemId":"i"}', true)).toBeNull();
    expect(readTransferSource('{"projectId":[],"itemId":"i"}', false)).toBeNull();
  });
});
