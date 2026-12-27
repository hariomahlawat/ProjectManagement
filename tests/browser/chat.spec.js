'use strict';

// Chat in a real browser (docs/ux/chat-improvements.md, L8): the things the JSDOM tests in
// wwwroot/js/chat.test.js cannot vouch for: a real page change, real focus and real layout.
// The page is a small stand-in for PRISM's layout (the chat root, the top-bar button, the same
// stylesheets and the scripts _ChatScripts.cshtml lists); the chat API is answered by the test.
// There is no live connection: chat then polls, as it does when SignalR is unavailable.
// Every answer carries PRISM's production headers (fulfillLikePrism), the security policy included.

const fs = require('node:fs');
const path = require('node:path');
// ./test also fails a test whose page breaks PRISM's content security policy.
const { test, expect } = require('./test');
const { fulfillLikePrism } = require('./helpers');

const repo = path.resolve(__dirname, '..', '..');
const scripts = Array.from(
  fs.readFileSync(path.join(repo, 'Pages', 'Shared', '_ChatScripts.cshtml'), 'utf8').matchAll(/src="~\/(js\/chat\/[\w.-]+\.js)"/g),
  (m) => m[1]);

const pageHtml = (body = '') => `<!doctype html><html lang="en"><head><meta charset="utf-8">
  <meta name="csrf-token" content="t"><title>PRISM</title>
  <link rel="stylesheet" href="/lib/bootstrap/dist/css/bootstrap.min.css">
  <link rel="stylesheet" href="/css/site.css"><link rel="stylesheet" href="/css/chat.css"></head><body>
  <header><button type="button" class="pm-chat-launcher" data-chat-launcher aria-label="Chat">Chat</button></header>
  <main>${body}</main>
  <div class="pm-chat" id="pmChat" data-chat-root data-current-user-id="me" data-api-base="/api/chat"
       data-messages-url="/chat-test/messages" data-max-length="4000" data-unsend-minutes="5" data-edit-minutes="15"></div>
  ${scripts.map((src) => `<script src="/${src}" defer></script>`).join('')}</body></html>`;

const bharat = {
  userId: 'b', displayName: 'Bharat Singh', rank: 'Lt Col', initials: 'BS', isActive: true, isOnline: true, unreadCount: 1,
  lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageSentUtc: '2026-12-27T05:00:00Z', lastMessageId: 2, lastMessageSenderUserId: 'b',
  lastMessagePreview: 'Draft minutes attached for comments',
};
const chetan = { userId: 'c', displayName: 'Chetan Kumar', rank: 'Maj', initials: 'CK', isActive: true, isOnline: false, unreadCount: 0, lastMessageUtc: null };
const history = {
  messages: [
    { id: 1, clientMessageId: 'c-1', senderUserId: 'me', recipientUserId: 'b', body: 'Is the trial report ready?', sentUtc: '2026-12-27T04:55:00Z' },
    { id: 2, clientMessageId: 'c-2', senderUserId: 'b', recipientUserId: 'me', body: 'Draft minutes attached for comments', sentUtc: '2026-12-27T05:00:00Z' },
  ],
  hasMore: false,
};

/** Serves the stand-in pages and answers the chat API. */
async function prism(page) {
  await page.route('**/chat-test/**', (route) => {
    const messages = new URL(route.request().url()).pathname.endsWith('/messages');
    return fulfillLikePrism(route, {
      contentType: 'text/html; charset=utf-8',
      body: pageHtml(messages ? '<section class="pm-chat-page" data-chat-page data-open-with="b" data-open-at="" data-open-view=""></section>' : '<h1>Dashboard</h1>'),
    });
  });
  await page.route('**/api/chat/**', (route) => {
    const url = new URL(route.request().url());
    const json = (body) => fulfillLikePrism(route, { body });
    if (route.request().method() !== 'GET') return fulfillLikePrism(route, { status: 204 });
    if (url.pathname.endsWith('/contacts')) return json([bharat, chetan]);
    if (url.pathname.endsWith('/groups')) return json([]);
    if (url.pathname.endsWith('/status')) return json({ userId: 'me', message: null });
    if (url.pathname.endsWith('/settings')) return json({ mutedGroupIds: [], doNotDisturbUntilUtc: null, doNotDisturbStatus: null });
    if (url.pathname.endsWith('/with/b/messages')) return json(history);
    if (url.pathname.endsWith('/unsent')) return json({ ids: [], hasMore: false });
    return json([]);
  });
}

test('recent conversations lead the list, and typed text is still there after a page change', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (error) => errors.push(error.message));
  await prism(page);
  await page.goto('/chat-test/dashboard');

  await page.locator('[data-chat-launcher]').click();
  const recent = page.locator('.pm-chat__contacts, .pm-chat').locator('[data-focus-key="contact:b"]').first();
  await expect(recent).toContainText('Bharat Singh');
  await expect(recent.locator('.pm-chat__contact-last')).toHaveText('Draft minutes attached for comments');
  // Bharat is under Recent, above Chetan, who has never been written to.
  const order = await page.locator('.pm-chat [data-focus-key^="contact:"]').evaluateAll((rows) => rows.map((r) => r.dataset.focusKey));
  expect(order).toEqual(['contact:b', 'contact:c']);

  await recent.click();
  const box = page.locator('.pm-chat__window textarea');
  await expect(box).toBeFocused();
  await box.pressSequentially('Sir, comments by 1500 h');

  // Another PRISM page: a real navigation, so only what was kept comes back.
  await page.goto('/chat-test/projects');
  const kept = page.locator('.pm-chat__window textarea');
  await expect(kept).toHaveValue('Sir, comments by 1500 h');
  await expect(page.locator('.pm-chat__window .pm-chat__bubble').last()).toHaveText('Draft minutes attached for comments');
  expect(errors).toEqual([]);
});

test('the Messages page keeps a conversation readable on a wide monitor', async ({ page }) => {
  await prism(page);
  await page.setViewportSize({ width: 1920, height: 1080 });
  await page.goto('/chat-test/messages');

  const log = page.locator('.pm-chat-page__pane .pm-chat__log');
  await expect(log.locator('.pm-chat__bubble').last()).toHaveText('Draft minutes attached for comments');
  const column = await log.boundingBox();
  const pane = await page.locator('.pm-chat-page__pane').boundingBox();
  expect(column.width).toBeLessThanOrEqual(58 * 16 + 1);
  expect(pane.width).toBeGreaterThan(column.width + 100); // the pane is wider; the column is centred in it
  expect(Math.abs((column.x - pane.x) - (pane.x + pane.width - column.x - column.width))).toBeLessThan(4);

  // The search box shares its row with the Chat settings gear only; the list shows the latest message.
  const tools = await page.locator('.pm-chat-page__tools').boundingBox();
  const search = await page.locator('.pm-chat-page__tools input[type="search"]').boundingBox();
  const gear = await page.locator('.pm-chat-page__settings').boundingBox();
  expect(search.width + gear.width).toBeGreaterThan(tools.width - 50);
  expect(Math.abs(gear.y + gear.height / 2 - (search.y + search.height / 2))).toBeLessThan(4);
  const fresh = await page.locator('.pm-chat-page__new').filter({ hasText: 'New chat' }).boundingBox();
  expect(fresh.y).toBeGreaterThan(search.y + search.height - 1);
  await expect(page.locator('.pm-chat-page__item').first().locator('.pm-chat__contact-last')).toHaveText('Draft minutes attached for comments');

  // A bubble at reading size, not the small docked size.
  const size = await log.locator('.pm-chat__bubble').last().evaluate((node) => parseFloat(getComputedStyle(node).fontSize));
  expect(size).toBeGreaterThanOrEqual(15);
});
