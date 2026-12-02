# Explain how memory works in the app — Design

Date: 2026-12-02. Status: design for review.

## Intent

The user asked whether a "free memory" option is worth having. The honest answer, which the user wants **inside the app** so that anyone with the same doubt gets a clear and honest picture:

- A generic "free RAM" button is mostly cosmetic. Emptying the apps' working sets moves their pages to the standby and modified lists; Windows already does this itself when memory is needed, and the apps pay a pause (and a disk read) to take their pages back. Emptying the standby list throws away Windows' cache, so apps and files are read from disk again. The "free" number goes up and soon comes back down. Free memory is unused memory.
- Neither action lowers the **committed memory**, which is the real limit.
- What helps: restarting a leaking app, focus mode, fewer apps that start with Windows, and knowing about a leaking driver (kernel pool).

The user decided: **the explanation in two layers (option C)** — an ⓘ next to each concept in the Memory view opens 2–3 sentences and a **Learn more** link; **Learn more** opens a page "How memory works", scrolled to that concept's section.

A one-shot "Trim background apps" action was designed first and then **dropped by the user**, after a technical check showed it rarely helps (Windows trims working sets itself when needed; modified pages must be written before their memory is free; trimmed apps pay soft or hard faults; a system-wide before/after sample cannot prove an effect). Section 6 of the page explains this instead.

## Goals

- Plain, short, technically correct texts in en, es and pt (pt-PT with "tu"), saying what Clearloft does, what it does not do, and why.
- Each concept in the Memory view has its ⓘ; the page holds the full text; both layers say the same thing.

## Non-goals and anti-goals

- No trim action, no standby-list purge, no "free RAM" on a timer.
- No agent, pipe or protocol change.
- Anti-goal: marketing language or promises ("speeds up your PC").

## Approaches

One sensible way: each concept has a short text (the ⓘ) and a long text (the page section) in the localization tables; a small reusable ⓘ control shows the short text in a `Flyout` with **Learn more**; one page shows the long texts. Dropped: a help page outside the app (the user asked for it in the app); only a page or only tooltips (the user chose both).

## The ⓘ control

- A small, subtle button with the info glyph next to a concept's label. A click (or Enter/Space) opens a `Flyout` with the concept's title, its short text, and a **Learn more** link. Accessible name: "About {concept}".
- **Learn more** closes the flyout and opens the page at that concept's section.

## Where the ⓘ goes (Memory view)

| Concept (section) | Next to |
|---|---|
| 1. In use, modified, standby, free | the "… GB of … GB in use" heading |
| 2. Committed memory | the "Committed … of …" line |
| 3. Kernel pools | the "Kernel pools …" line |
| 4. Compressed memory | the "Compressed …" line (when shown) |
| 5. Focus mode | the Focus mode switch |
| 7. Apps, private memory and leaks | the Apps column header row |
| 8. Restart | the Restart button |
| 9. Start with Windows | the Start with Windows column header row |

Section 6 has no ⓘ; the page intro points to it, and a **How memory works** link at the bottom of the Memory view's top card opens the page at its start.

## The page "How memory works"

A `ContentDialog` or a full-height side pane (builder's call) with a title, a short intro and one section per concept, in order. It scrolls and fits a 960 × 600 window. The short text of each concept is the first one or two sentences of its long text (marked below with ‖ where the short text ends).

Intro: "What the numbers in this view mean, what Clearloft does with memory, and what it does not do."

1. **In use, modified, standby and free.** *In use* is memory that apps and Windows are using now. *Standby* is Windows' cache: pages that may be needed again, which Windows gives to any app that asks, at once. ‖ *Modified* holds changed pages that must be written to disk before the memory can be reused. *Free* is memory with nothing in it. *Available* is standby plus free. A large standby list and little free memory is normal and good: free memory is unused memory.
2. **Committed memory.** The memory that apps and Windows have committed: Windows guarantees it a place in RAM or in the page file. It is the real limit. ‖ When it reaches the commit limit and the page file cannot grow, new allocations fail and apps can crash. Cleaning or trimming does not lower it; only closing or restarting the app that holds it does. If it stays near the limit, a larger page file or more RAM helps.
3. **Kernel pools.** Memory used by Windows itself and by drivers. When the non-paged pool grows over days without stopping, a driver is usually leaking memory. ‖ The non-paged pool can never go to disk. Update your drivers and restart Windows; no app can free it.
4. **Compressed memory.** Windows compresses pages that are not in use and keeps them in RAM in less space, instead of writing them to disk, because that is faster. ‖ It is part of normal memory management.
5. **Focus mode.** Gives the apps in the background a low memory priority, so when memory is short Windows reuses their cached pages first and the app you use keeps its own. ‖ It also empties, once, the apps that stay idle for five minutes; they take their memory back as they use it again. When you turn it off, when the helper exits, and after a crash, every app gets its own memory priority back.
6. **Why there is no "free memory" button.** Such buttons do two things. Emptying the apps' working sets moves their pages to the standby list (unchanged pages) or the modified list (changed pages, which must be written to disk first); each app takes back what it uses, at a cost: a short pause, and a read from disk if its pages were reused meanwhile. Windows already does this by itself when memory is needed, so doing it in advance rarely helps. Emptying the standby list throws away Windows' cache, so apps and files are read from disk again and the PC is slower for a while; the "free" number goes up for a short time only. Neither lowers committed memory, which is the real limit. What helps is in the other sections: restarting an app that leaks, focus mode, and fewer apps that start with Windows.
7. **Apps, private memory and leaks.** *Private* is the memory an app has committed for itself. *Working set* is the app's memory in RAM now, including memory it shares with other apps, such as program files. ‖ Private memory counts in committed memory. Clearloft keeps 24 hours of history and marks an app whose memory keeps growing; restarting such an app gives its memory back.
8. **Restart.** Asks the app to close as if you closed its windows, so it can ask you to save, then starts it again. ‖ If it does not close, Clearloft offers to end it, with a warning: ending an app loses the work it has not saved.
9. **Start with Windows.** Apps that start when you sign in use memory from the start. Turning one off uses the same setting as Task Manager. ‖ You can undo it with the same switch, in Clearloft or in Task Manager.

## Constraints

- Every string in all three resx files (a title, a short text and a long text per concept, plus the page title, intro, **Learn more**, "About {0}" and the link text); `LocalizationTests` must pass.
- UI-bound code on the UI thread. No agent, pipe or protocol change.
- The texts are the ones above, translated faithfully; no new claims in translation.

## Left to the builder

- `ContentDialog` or side pane; how the page scrolls to a section.
- The ⓘ control's look, consistent with the existing header styles.
