import type { Page } from "@playwright/test";

/**
 * The header a direct `page.request.post` needs: every POST in Chillin must carry the page's
 * antiforgery token (App_Start/FilterConfig.cs), which the pages put in a meta tag. Fetches a page
 * with the same session to read it, so it works whatever page `page` is on.
 */
export async function tokenHeader(page: Page): Promise<Record<string, string>> {
  const html = await (await page.request.get("/")).text();
  const token = html.match(/name="request-verification-token" content="([^"]+)"/)?.[1];
  if (!token) throw new Error("no request-verification-token on the start page - logged in?");
  return { RequestVerificationToken: token };
}
