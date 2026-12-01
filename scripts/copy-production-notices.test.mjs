import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, readFile, symlink, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { copyProductionNotices } from './copy-production-notices.mjs';

async function fixture(work) {
  const base = await mkdtemp(path.join(os.tmpdir(), 'luma-notices-'));
  try {
    const root = path.join(base, 'root'); const outside = path.join(base, 'outside');
    await mkdir(path.join(root, 'node_modules'), { recursive: true }); await mkdir(outside);
    await writeFile(path.join(outside, 'package.json'), JSON.stringify({ name: 'fixture', version: '1.0.0' }));
    await writeFile(path.join(outside, 'LICENSE'), 'original fixture license\r\n');
    await work(root, outside, path.join(base, 'output'));
  } finally { await rm(base, { recursive: true, force: true }); }
}
async function lock(root, location) {
  await writeFile(path.join(root, 'package-lock.json'), JSON.stringify({ packages: { [location]: { version: '1.0.0' } } }));
}
test('reject dot segments instead of reading an escaped package', () => fixture(async (root, outside, output) => {
  await lock(root, 'node_modules/../../outside');
  await assert.rejects(copyProductionNotices(root, output), /Unsupported|Unsafe/);
}));
test('reject a package junction even when lockfile does not declare a link', () => fixture(async (root, outside, output) => {
  await symlink(outside, path.join(root, 'node_modules', 'fixture'), 'junction');
  await lock(root, 'node_modules/fixture');
  await assert.rejects(copyProductionNotices(root, output), /Unsupported|Unsafe/);
}));
test('reject a linked scope ancestor', () => fixture(async (root, outside, output) => {
  await mkdir(path.join(outside, 'fixture'));
  await writeFile(path.join(outside, 'fixture', 'package.json'), JSON.stringify({ name: '@scope/fixture', version: '1.0.0' }));
  await writeFile(path.join(outside, 'fixture', 'LICENSE'), 'scope fixture');
  await symlink(outside, path.join(root, 'node_modules', '@scope'), 'junction');
  await lock(root, 'node_modules/@scope/fixture');
  await assert.rejects(copyProductionNotices(root, output), /Unsupported|Unsafe/);
}));
test('installed production notices retain every original byte', async () => {
  const output = await mkdtemp(path.join(os.tmpdir(), 'luma-production-notices-'));
  try {
    const root = path.resolve(import.meta.dirname, '..');
    const manifest = await copyProductionNotices(root, output);
    assert.equal(manifest.length, 28);
    for (const entry of manifest) for (const notice of entry.notices)
      assert.deepEqual(await readFile(path.join(output, entry.directory, notice)), await readFile(path.join(root, entry.location, notice)));
  } finally { await rm(output, { recursive: true, force: true }); }
});
