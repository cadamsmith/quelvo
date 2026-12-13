// The sitemap: every built page except 404, at its canonical URL (with the trailing slash Cloudflare serves it at).
// test/built-site.test.ts fails when a page is built but missing here.
import type { APIRoute } from 'astro';

export const pages = ['/', '/evals/', '/case-studies/eshop-mvc/'];

export const GET: APIRoute = ({ site }) => {
  const urls = pages.map((p) => `  <url><loc>${new URL(p, site)}</loc></url>`).join('\n');
  return new Response(
    `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${urls}\n</urlset>\n`,
    { headers: { 'Content-Type': 'application/xml' } },
  );
};
