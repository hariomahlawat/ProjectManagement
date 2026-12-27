# Chat: review (27 Dec 2026) and improvement plan

Done at `286bdef9e`: a reviewer who had not seen the earlier chat reviews read the server and
browser code, and chat was used as two accounts on a copy of the development data (docked
windows, the Messages page at 1366, 1920 and 2560 px, a phone at 390 px, Dark).

**Verdict:** UX 7.5/10, code 8/10. Nothing High. No path lets a person read, search, react in
or download from a conversation they are not part of; a group member sees nothing from before
they joined. Sending files was not tried in this review; nothing was checked on the production
server.

Part 1 fixes what is weak today. Part 2 is new features, each waiting for the owner's word.

## Findings

| # | Finding | How it was seen |
|---|---|---|
| M1 | A half-typed message, and a message marked "not sent", are lost when the person opens another PRISM page. A send followed at once by a link click can be cut off without trace | Typed, opened Projects: the box was empty |
| M2 | People flicker Online, Offline, Online for everyone each time they open another page | Watched from a second account |
| M3 | The first-open tips come back in every new browser (the answer is kept per browser) | New browser, same account |
| M4 | The contact list is every account from A to Z: recent conversations are not on top and show no last message | Live |
| M5 | The Messages page list shows no last message; its search box is cut to "Search mes"; on wide screens the text is 13.6 px and the two sides of a conversation sit up to 1,200 px apart | Measured at 1366, 1920, 2560 |
| M6 | Message search and the catch-up after a reconnect read every message the person can see; fine today, slower each year as messages are kept for good | Code; cost not measured |
| L1 | A PRISM record link shows twice: the long address, then its card | Live |
| L2 | Long names are cut in the docked window title with no way to read them | Live |
| L3 | Mute (groups) and do not disturb are kept per browser and do not follow the person to another PC | Code |
| L4 | A second tab with no window open clears a conversation's unread count on any read, also when a newer message has arrived since | Code |
| L5 | Accounts that are disabled or removed stay members of groups: they count toward the 50 limit and only a manager can remove them | Code |
| L6 | Test and service accounts see the chat button and can send, but nobody can reply to them | Code |
| L7 | No sound for a message that arrives before the person has clicked or typed on a freshly opened page. This is the browser's rule and stays; the tab title and the window still show the message | Code |
| L8 | Thin tests: presence on connect and disconnect, the group lock and duplicate sends on real PostgreSQL, anything in a real browser | Code |

## Part 1: fix the weak spots (in this order)

Each is one small PR, merged when CI and the Codex review are clean.

1. **This plan.**
2. **Typed text survives a page change** (M1). Drafts and messages that
   failed or were still sending are kept for the tab (`sessionStorage`, per user, removed when
   sent, on sign-out and when the tab closes). Sends use `keepalive` so a click right after
   Enter does not cut them off. This changes one earlier rule (drafts were kept in memory only);
   nothing is written to `localStorage` and nothing outlives the tab.
3. **No offline flicker** (M2). The server waits a few seconds before telling others someone
   went offline, and says nothing if they are back in that time.
4. **Tips once; recent conversations on top** (M3, M4). Tips are for people who have not
   chatted yet: anyone with a conversation never sees them again, on any computer. The contact
   list starts with **Recent** (people and groups by latest message, with its opening words),
   then everyone else as now.
5. **Messages page** (M5). Last message in the list, a full-width search box, a reading width
   and text size for large screens, and the same on a phone.
6. **Record link once; long names** (L1, L2). A message that is only a record link shows its
   card alone; inside a sentence the link reads as the record's name. The window title shows the
   full name on hover and wraps to two lines when it must.
7. **Speed and settings that follow the person** (M6, L3). Indexes for search and catch-up;
   mute and do not disturb kept on the server (one migration, additive).
8. **Smaller ones** (L4 to L6, L8). The second-tab count, former accounts leave groups, the
   chat button hidden for accounts nobody can reply to, and the missing tests.

Deployment: PRs 2 to 6 change scripts, styles and one in-memory timer only; no migration, no
setting. PR 7 adds one additive migration. A page already open keeps its old scripts until it is
reloaded, as with every chat release.

## Part 2: new features (owner decides each)

Ordered by what I expect to help most in an office that already works in PRISM.

| # | Idea | What the person gets | Size |
|---|---|---|---|
| A | **Discuss this record** | A button on a project, task, document or idea opens a chat with the record's card already attached, so the other person sees at once what is meant | Small |
| B | **Make it a task** | From a message's toolbar: an action task for that person with the text and a link back to the message. Remind me stays for one's own reminders | Medium |
| C | **Catch up** | After leave or a weekend: one panel with unread conversations, messages that mention the person, and questions put to them that they have not answered | Medium |
| D | **Noted by** | For a group message its sender sees who has not yet marked it Noted, and can nudge them. A light form of the parked announcements, with no new kind of message | Small |
| E | **Saved messages** | Star a message; one list of everything starred | Small, one migration |
| F | **Windows notification** | A small pop-up when PRISM is in the background. Works without Internet; each person allows it once in the browser | Small |
| G | **Photos instead of initials** | The person's photo where PRISM already holds one | Small |
| H | **Files and links of a conversation** | One tab listing everything exchanged in that chat | Medium |
| I | **Forward** | Send a message or file on to another chat (files are not copied; the allowance counts once) | Medium |
| J | **Send later** | For example at 0900 h tomorrow | Medium, one migration, a worker |
| K | **Quick replies** | "Noted, sir", "Will revert by…", "Please call": a short personal list | Small |
| L | **Groups kept by PRISM** | For example all project officers: membership follows the role, nobody keeps the list by hand | Medium |

Decisions that come first: for B, who may give a task to whom (the task module's own rule
should apply); for D, whether the nudge is automatic; for G, which photo is the person's; for L,
which roles get a group and whether people may leave it.

Still parked or dropped, unchanged: announcements, project-linked conversations, an
administrator's view of chats, voice notes, emoji picker.

## Status

- 27 Dec 2026: plan written (#3511). Part 1: PR 2 typed text #3512, PR 3 offline flicker #3513,
  PR 4 tips and recent conversations #3514, PR 5 Messages page #3515, PR 6 record link once and long
  names #3516, PR 7 speed and settings that follow the person #3517 (cost measured, see
  docs/chat.md), PR 8 smaller ones #3518. Part 1 is complete; Part 2 waits for the owner. In PR 8, a former account keeps its place in
  the member list but no longer counts toward the 50; it is not removed by itself, because a
  switched-off account can come back and would lose the group's earlier messages.
- 27 Dec 2026: cold independent review of Part 1 (UX 8, code 8; no High, no security finding).
  Fixed (#3519): a settings choice whose save failed is kept and sent again; the status
  message stays in view under Recent; the Messages page explains itself to a test or service
  account; typed text is removed when the session ends; a message left sending goes again at
  page start and a failed one marks its row; the over-50 case is written down. Left as they
  are: two settings changes at the same instant from two computers (4), the one-time upload
  from a computer unused since the upgrade (5), a test of the search query plan (9), an
  admin purge and an open page's latest line (10), message text in the list being readable
  over the shoulder (11, the owner's call), the page height figure (13).
- 27 Dec 2026: the owner chose A, F and C from Part 2 after seeing the mockup
  (`docs/ux/mockups/chat-part2.html`). Decisions: A suggests the people named on the record;
  F shows the sender's name only, never the words; C keeps "Waiting for your answer", said to
  be a guess. A (Discuss this record) is built: project overview, action task, project idea
  and repository document reader. IT, MOLTI and SRE projects have no card yet, so no button.
  F (pop-up on the computer) is built: browser notification, name only, one per conversation,
  quiet under do not disturb and mute; its switch is its own button beside the sound button.
  Not checked on the production server: that PRISM is opened over https there, which it needs.
  C (Catch up) is built as a view over the page, opened from the chat list card or the
  Messages page: mentions, questions (a guess, said so), unread chats, mark everything as
  read (second click, no undo). It does not show "since your last visit": PRISM does not
  record visits.
