import fs from 'node:fs';
import path from 'node:path';
import {
  REPO_ROOT,
  parseCliArgs,
  resolveSelectedProducts
} from './products.config.mjs';
import { smokeProduct } from './smoke-product.mjs';

/**
 * Published artifact smoke test entrypoint.
 *
 * Supports both:
 *  - New 4-product publish layout: publish/<ExcelAgent|WordAgent|PdfAgent|PptAgent>/
 *  - Legacy single-host publish layout: publish/Studio.Host/ or publish/
 */
async function main() {
  const { flags } = parseCliArgs(process.argv.slice(2));
  const selected = resolveSelectedProducts(typeof flags.product === 'string' ? flags.product : 'all');

  // Backward compatibility: if legacy `publish/Studio.Host.exe` or `publish/Studio.Host.dll`
  // sits directly under `publish/` (from old publish-local.ps1), detect it automatically.
  const flatLegacyPublish =
    fs.existsSync(path.join(REPO_ROOT, 'publish', 'Studio.Host.exe')) ||
    fs.existsSync(path.join(REPO_ROOT, 'publish', 'Studio.Host.dll'));

  for (const product of selected) {
    await smokeProduct(product, {
      published: true,
      publishDir:
        typeof flags['publish-dir'] === 'string'
          ? flags['publish-dir']
          : flatLegacyPublish && !fs.existsSync(path.join(REPO_ROOT, 'publish', product.name))
            ? path.join(REPO_ROOT, 'publish')
            : undefined,
      skipStdio: Boolean(flags['skip-stdio']),
      dryRun: Boolean(flags['dry-run'])
    });
  }

  console.log(`\nALL PUBLISHED SMOKE CHECKS PASSED (${selected.map((p) => p.name).join(', ')}).`);
}

main().catch((err) => {
  console.error('\nPUBLISHED SMOKE FAILED:', err?.message || err);
  process.exitCode = 1;
});
