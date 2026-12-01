// Copy the installed, locked production closure, including upstream-declared type dependencies.
import { readFile, readdir, mkdir, copyFile, writeFile, lstat, realpath } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export async function copyProductionNotices(root, destination) {
  root = path.resolve(root);
  const realRoot = await realpath(root);
  function contained(base, candidate) {
    const relative = path.relative(base, candidate);
    return relative !== '' && relative !== '..' && !relative.startsWith('..' + path.sep) && !path.isAbsolute(relative);
  }
  const lock = JSON.parse(await readFile(path.join(root, 'package-lock.json'), 'utf8'));
  const manifest = [];
  for (const [location, entry] of Object.entries(lock.packages)) {
    if (!location || entry.dev) continue;
    const segments = location.split('/');
    if (!/^node_modules\/(?:[@\w.-]+\/)*[@\w.-]+$/.test(location) || segments.some(part => part === '.' || part === '..') || entry.link)
      throw new Error(`Unsupported production package location: ${location}`);
    const source = path.resolve(root, location);
    if (!contained(root, source)) throw new Error(`Unsafe production package location: ${location}`);
    let pkg;
    try {
      // Check each installed ancestor: realpath containment alone allows internal links.
      let ancestor = root;
      for (const segment of segments) {
        ancestor = path.join(ancestor, segment);
        const attributes = await lstat(ancestor);
        if (attributes.isSymbolicLink() || !attributes.isDirectory()) throw new Error(`Unsafe linked package location: ${location}`);
      }
      if (!contained(realRoot, await realpath(source))) throw new Error(`Unsafe real package location: ${location}`);
      const packageFile = path.join(source, 'package.json');
      const attributes = await lstat(packageFile);
      if (attributes.isSymbolicLink() || !attributes.isFile()) throw new Error(`Unsafe package manifest: ${location}`);
      pkg = JSON.parse(await readFile(packageFile, 'utf8'));
    }
    catch (error) { if (entry.optional && error.code === 'ENOENT') continue; throw error; }
    if (pkg.version !== entry.version) throw new Error(`Installed version differs from lock: ${location}`);
    const notices = (await readdir(source, { withFileTypes: true }))
      .filter(file => file.isFile() && /^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)(\.|$)/i.test(file.name));
    if (!notices.length) throw new Error(`Missing installed license: ${location}`);
    const label = `${location.replaceAll('/', '__')}-${pkg.version}`;
    const target = path.join(destination, label);
    await mkdir(target, { recursive: true });
    for (const notice of notices) await copyFile(path.join(source, notice.name), path.join(target, notice.name));
    manifest.push({ name: pkg.name, version: pkg.version, license: pkg.license ?? entry.license,
      location, directory: label, notices: notices.map(file => file.name) });
  }
  await writeFile(path.join(destination, 'npm-production.json'), JSON.stringify(manifest, null, 2) + '\n');
  return manifest;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  if (process.argv.length !== 4) throw new Error('Usage: node copy-production-notices.mjs ROOT LICENSE_DIRECTORY');
  const manifest = await copyProductionNotices(path.resolve(process.argv[2]), path.resolve(process.argv[3]));
  console.log(`Preserved installed notices for ${manifest.length} locked production dependencies.`);
}
