# PowerReviewer Studio — decisions and delivery plan

Studio is the desktop client of PowerReview and PowerReviewer. The earlier CLI, harness, and Neovim work was clean at `850a367` before starting this application.

## Probes and constraints

- On Windows x64 a .NET 10 WinForms probe loaded a packaged page at a WebView2 virtual HTTPS origin, received a `postMessage` and read the returned DOM. Edge/WebView2 159 is installed. The app can ship as a local .NET application without a separate Chromium distribution, web server, port, account or Node runtime. Keep the [local origin](https://learn.microsoft.com/microsoft-edge/webview2/concepts/working-with-local-content) isolated and [check message sources](https://learn.microsoft.com/microsoft-edge/webview2/concepts/security).
- Playwright against installed Edge confirmed range selection, CSS Highlights and ResizeObserver. Use a bundled React/TypeScript interface, Monaco's original/modified models for source and diff, and native desktop file picking. Test the same .NET operations through a line-delimited bridge and the actual embedded window.
- Markdig's advanced pipeline with precise source locations gave offsets 19–23 for bold `works` following an emoji and 54–59 for a table cell. Literal nodes need explicit spans. Map DOM ranges to the canonical UTF-16 source, then translate columns to PowerReview's UTF-8 convention. Rendered annotations must not change document layout. Sanitize untrusted Markdown before display.
- PowerReview already owns assignments, hosted checks, unread reply groups, iterations, snapshots and draft approval. Azure offers [PR lookup by ID](https://learn.microsoft.com/rest/api/azure/devops/git/pull-requests/get-pull-request-by-id?view=azure-devops-rest-7.1) and [add/delete likes](https://learn.microsoft.com/rest/api/azure/devops/git/pull-request-comment-likes?view=azure-devops-rest-7.1). Use the selected organization and existing credentials. Cached workspace sessions also provide discovery scopes when no explicit profile exists.
- The configured OpenCode V2 `mcp.servers` include two enabled stdio servers and seven disabled Entra OAuth entries. Real `tools/list` calls found 9 Recall tools and 24 Replay tools. Use independent explicit enablement, the configured redirect URIs, scoped read operations, lazy catalogs and private evidence. Connectors can be unavailable without preventing ordinary reviews.

## Milestones

1. Platform primitives: immutable edit attribution, exact historical comparisons, discovery and reaction parity. Exercise with real Git, mock provider and concurrency tests.
2. Harness: trusted dotfile connector import, OAuth, multimodal evidence and contextual private agent conversations with delegation. Check live local catalogs and isolated test transports.
3. Desktop backend: durable inbox preferences, queue and concurrency, workspace/session management, local documents, drafts, evidence and voting via typed host operations. Test persistence, isolated failures and publication boundaries.
4. Desktop UI: discovery, review cockpit, comparisons, Markdown/source correspondence, discussion layout, AI, evidence and queue. Exercise the complete workflows with the real backend, inspect screenshots at multiple sizes and refine.
5. Package and document the Windows desktop app. Verify launch from a clean distribution, startup discovery, configuration resolution, tests and Git hygiene.

## Findings from the implementation

- The Windows project uses WPF with WebView2, including the native file and folder pickers. Both transports call the same subject-addressed Studio service. No browser is installed by the app. Visual state such as detached cards stays in React; the collaboration engine remains authoritative for draft status, attribution and version checks.
- An isolated copy of an existing Azure workspace provided discovery scopes without a configured profile. The live feed changed from 49 to 48 candidates between runs, including 20 authored PRs both times. The second read picked up an additional thread. Edge exercised a six-iteration PR with 12 files at the tip, 13 at iteration five, eight between five and six, 17 discussion cards, three findings and evidence. The compact UI was checked at 940 × 610. Azure writes were tested only against fixture transports.
- Selection tests cover both directions of source/rendered annotations, byte offsets after an emoji, local images and a detached card. The bridge fixture runs a real isolated C# sample, consults multiple configured roles and routes follow-ups to a linked draft's original role. It schedules simultaneous different subjects, holds a second job on the same subject, cancels waiting work, and checks restart persistence.
- Real catalog tests returned five permitted Recall operations and fourteen Replay operations. A missing Playwright Node executable prevented web retrieval until the adapter supplied an installed Node path. A live Studio question then retrieved the Microsoft Learn C# iteration statements page and cited its `foreach` heading. Windows synchronous frame capture stalled with an active stdio pipe; closed-stdin capture using Replay's JSON CLI returned the JPEG from 00:01 of a public CC0 sample. The seven Microsoft definitions reported sign-in required. No authenticated corporate MCP retrieval was assumed.
- Packaging uses a self-contained win-x64 publish, WiX per-user MSI with a Start shortcut, and a portable ZIP. `Test-Package.ps1` exercises extracted payloads with temporary config and workspaces. See [the Studio guide](../studio/README.md) for build and usage.

## 0.2 feedback pass

- The local failed-run history contained two rejected `auto` plus explicit effort combinations, followed by a 1,200-second review deadline with four of ten investigations finished. A generic cancellation exception was not proof of operator cancellation. The harness now records a separate deadline event, retains the plan and exposes phase, topic, file location, count, retry and time information. Older failed records with matching deadline evidence are interpreted without rewriting the queue.
- Copilot SDK model discovery offered 26 choices, including Auto. Reasoning choices and defaults differ by model. The picker uses the runtime's capability metadata rather than a global list. Optional planner roles are distinct from explicitly requested specialist passes.
- The second discovery probe found 47 active PRs and resolved all 47 iteration counts. Ten supplied timestamped vote updates. Reviewer order alone cannot establish the last person to vote. The creation date is the PR's, not the session's. The browser check verified both GitOps disclosures on the reported PR, a retry configured from its recorded job, and expandable progress.
- The Mofta7.Core adapter shares a per-target token source and keeps the existing protected MSAL persistence. All nine source catalogs were reachable with the operator's current sign-ins. A synthetic missing connection exercised the warning before scheduling and the retained job warning. No account credentials are sent to the web interface.
- Regression coverage includes multi-specialist planning, user cancellation versus time budget, bulk cleanup of merged sessions, sanitized mixed Markdown/HTML, model-aware reasoning, and returning to an in-progress configuration after visiting Connections. Portable publish folders include the application version to avoid replacing an open copy.

## 0.13 feedback pass

- A check reported as "failed" had never run. The reporting machine's policy refuses TLS to `api.nuget.org`, and .NET's single-file mode requests a native compiler package even for a program without packages. With `PublishAot=false` the same kind of program ran in 2.9 s instead of failing after 19.6 s. With the user's own NuGet settings and package folder, a package that was already there took 3.5 s and a new one from the approved feed 22.3 s. The v2 address of nuget.org answers on that machine, but it would go around the policy that blocks v3, so it isn't used. Outcomes now separate "never got to answer" from "failed", for old records too.
- Agent-written programs run at low integrity with a restricted token and in a job. Probes in C#, PowerShell 7, Windows PowerShell, Python and Node could work in their own folder and were refused everywhere else, including the registry key that holds PATH. Processes they left behind ended with them. This does not limit reading or the network. Containers do.
- Two test runs never returned. NuGet greets its sign-in helper (`CredentialProvider.Microsoft.dll -Plugin`) first and tells it which process to watch afterwards. If `dotnet run` ends in between, the helper stays for good. It keeps the folder it was started in and, through inherited handles, the output of whoever started the review. Playing NuGet and leaving at that moment reproduced it every time. In practice it took a busy computer: eight trials at a time ran cleanly for six minutes and left ten helpers within twenty seconds once a build ran beside them. Protected programs never had this problem, because they run in a job and get only their own three handles. Now every local program does.
- A protected program couldn't write to the clipboard, but it could empty it, because the clipboard belongs to the window station and not to the desktop. Checks now have a desktop on the second station Windows gives each sign-in, which browsers use for their sandbox. A message box fails there at once instead of waiting for somebody to answer it. The desktop and the check's token name the user in their access lists. By default, what an administrator creates is open to administrators only, and in a trial with such lists not one check started (`0xC0000142`), in any language. `AppData\LocalLow` and `Software\AppDataLow` stay writable by Windows' design. Closing them too would take a write-restricted token, which breaks much of what these programs need.
- Several questions about one version prepare the same snapshot at the same moment, which failed in the store until readers shared the file. Each question keeps the snapshot it was asked about. Cancelling can finish an answer on the calling thread, so the queue takes a copy before it cancels and never does so inside its lock.
- A review's finished steps are found by the exact question, which includes the format agents answer in. A convenience field on citations would have made every interrupted review start over after the update. It lives on the stored answer instead, and a test pins the agent-facing format to its 0.12.1 value. A run started by 0.12.1 and killed during verification was resumed by the new build with only the two open verifications repeated.

## 0.14 Writing about code

- Selected lines stay highlighted when the cursor moves to a comment or a question, but the browser copies only where the cursor is. Ctrl+C then did nothing just when the lines looked selected. Studio now answers the copy itself in that case. Clearing a selection clears its highlight, so what looks selected is what gets copied.
- Spelling comes from Windows (`ISpellChecker`), not from the browser. A page can't read what the browser found, so its own menu couldn't correct anything, and code would be full of red lines. A comment takes 1–4 ms, 4,000 characters 16 ms, suggestions 4–21 ms per word. Of 621 words developers use every day, the US English dictionary rejects 189, so Studio brings a list of its own, and the names in the opened files count as known. Adding a word to the dictionary of Windows would change it for every program, so the user's words are kept with Studio.
- The squiggles sit in a second layer with the same text in the same places. The text box itself stays an ordinary one, so Undo, input methods and screen readers keep working. Everything Studio inserts goes through the browser's own editing command. Setting the value instead would forget everything before it.
- A model that rewords tends to lose what it doesn't understand. People, links and blocks of code are taken out before it sees the text and put back afterwards. If one is missing, it is asked once more. What can't be checked with certainty, such as a lost "maybe", becomes a note and not an error. Rewording has no review behind it: no snapshot, no tools, no stored run.
- An open dialog makes everything outside of it unreachable, including a menu that belongs to a field in the dialog. Such panels are now attached to the dialog.
- React doesn't notice focus that moves while it updates the page. A closing menu hands its focus back at that moment, and React's own selection event then stayed silent in that box. The box listens to the browser's event instead.

## 0.15 Conversations

- The specialists a review can choose from are part of its identity: a finished step is found by the exact question, and the list is in it. The agents of conversations therefore live beside them. A test still pins the formats of all nine review steps, so an interrupted review continues after this update.
- An agent that asks another one waits for it, and both need one of the few places for running agents. With a single place they would wait for each other forever. An agent now lends its place while it waits and takes it back afterwards. What a colleague finds out isn't lost if the call is cut short: the leader hears it in a second pass.
- An agent's question to the user is a state of the conversation and not a message that can be missed. Reading it doesn't clear it. Only answering, dismissing or postponing it does.
- Numbers persuade, so where they come from is part of the picture. "Measured" needs a record of the measurement in the same run. Otherwise the chart says that its source is missing.
- JSON writes a Hebrew letter or a quotation mark as six characters. Conversations now reach the model as readable text, which leaves more room for what was said. Reviews keep the old way, because their finished steps are found by that text.
- Studio draws flowcharts, sequences and state diagrams itself, without another dependency. Words on arrows get a layer of their own, so they can't cover each other. A diagram that is too wide for its place is laid out downwards. Whatever Studio can't read stays the text it is, and labels never become HTML.
- How a conversation was left is kept outside of its frame: mode, agent, attachments and reading position. Docked, floating and expanded are three frames around the same thing, so moving it loses nothing.
- Raising a floating window must not move it in the page. An element that is moved while the mouse button is down doesn't get the click, and the first click into a window behind another one did nothing. Only the stacking number changes now.
- The code editor asks whatever is under the pointer for its class name as text. A drawing has none, and pointing at the new sign beside the line numbers threw an error. Signs inside the editor let the pointer through to their button.

## 0.16 From a conversation to a comment

- A person signs the comment, so the writer may know only what was said. Names of code, numbers and links are compared with the conversation, the code and the discussion. So are phrases that give the conversation away, and claims that the author tried something. The model gets one chance to correct itself. What stays becomes a note for the author and never a silent change. If the second version is worse, the first one wins.
- "Lines 10–25" in the name of a source once proved that something takes 25 minutes. References to lines and other numbers are compared separately now. Numbers of one digit aren't questioned, because they usually come from counting.
- The code under review can be about agents or conversations itself. A word that occurs there gives nothing away.
- How somebody writes is learned from comments in this review and in recent ones of the same organization. Agents post under the same account, so whatever was a draft of an agent is left out. The samples aren't part of what the text may rest on: if a name from them turns up, it counts as invented.
- A model tends to start a suggestion at the first column. The indentation of the lines it replaces is put back, but only if there was none at all. Less indentation can be the point of a change.
- The text is written in the background and opens by itself only if nobody is typing. Otherwise the next words would end up in another box. It survives its conversation, its tab and a new version of the pull request, and looks for its lines once more before it opens.
- The box for a comment scrolls itself into view. Jumping to its lines afterwards put them in the middle and the Save button below the edge. Only the view of all files still jumps, because there the page scrolls and not the editor.
- A conclusion stands where the conversation ended and not on top. A long conversation opens at its end, and nobody would have seen it.

## Whole discussions (0.17.0)

A real pull request with one document, 36 discussions and 41 open drafts showed where the panel misled its reader. A submitted answer seemed lost, because it had been a card of its own and then became a line in a discussion the default list left out. A colleague with 17 messages couldn't be found, because the faces were built from the filtered list.

- **A draft for a discussion is part of it.** `gather` moves replies, likes and new states into the thread's card. Filters, voices and counts look at the whole (`whole`), and `together` decides what the card needs from its reader. What is approved always comes first.
- **All is the default.** A filter should be something the reader did.
- **The text never forgets.** Comments that are done, snoozed or filtered keep an empty mark. Opening one from there (`peeked`) changes neither the list nor the filter.
- **The number means the comment.** A private conversation about a comment has the comment's ID as its topic. Whatever opens one has to say which of the two it wants.
- **A click selects nothing.** Rendered text used to select the block under the pointer, which put the toolbar on screen at every click.
- **Links are steps.** `trail.ts` puts jumps inside a page into the window's one history. The page only says where it was and goes where it is told, so Back works in the same order as everywhere else.
- **Files wait with their draft.** The text has `attachment:<hash>/<name>`. The core sends the files right before the comment and replaces the references in what it posts. Names on Azure contain the hash: the same file isn't sent twice, and two screenshots called `image.png` don't collide. For reading, Studio takes only the pull request and the file name from an address and builds its own request, so a comment can't make it call anything else.

## Changes in rendered text (0.18.0)

A design document is read, not executed. Its reader wants to know which statements changed, and a source diff answers a different question. In the document this was made for, a step from one version to the next had 37 changed regions in its source, mostly long lines with a few new words.

- **Structure first, words second.** `tracked.ts` renders both versions and compares their blocks: equal ones by what a reader would see of them, then the rest by how many words they share. Only pairs are compared word by word. Source positions would have been simpler, but then every rewrapped paragraph would be a change.
- **Marks never change the text.** New words are wrapped. Removed words are empty elements that draw their text with CSS. So selections, comment positions, search and copying work as they do without marks. The tests check this on hundreds of random edits, and that the older text can be read back from the marks.
- **What was removed is not part of this version.** Comments can't attach to it there. A comment on removed lines goes to the old side of the comparison, with the old line numbers.
- **Single words that survive between two rewritten passages are not kept.** They are coincidence, and a text full of them can't be read.
- **It is a layer, not a mode.** It belongs to the document and not to the comparison, so it stays when somebody goes from one pair of versions to another.

## Catching up (0.19.0)

Coming back to a pull request, a reader had to put together four lists: news, discussions, AI verdicts and a diff. The parts were there. What was missing was one order to go through them, and a memory of how far one got.

- **A trail, not a dashboard.** The numbers at the top lead somewhere, and the list goes on where it stopped. It ends when the reader says so. "Seen" can't do that job, because it is over as soon as somebody opens the review.
- **Status is not evidence.** *Fixed* on Azure means that somebody closed a discussion. Only a check of the loaded version says *addressed*, and only if the discussion is still the one it looked at. Everything else says that nobody checked.
- **Changes have names.** `listChanges` and `lineChanges` give each a fingerprint of its section and words. The page and the list work out the same one independently, so looking at it in either place counts in both, and a change that is edited again is new again. The layout file keeps fingerprints and no text.
- **The list is about the newest version**, whatever is on screen. It classifies discussions itself, since the panel beside a historical comparison doesn't.
- **What is left is a list of facts.** Studio doesn't recommend a vote. Unknowns are listed as unknown.

## Inbox subscriptions (0.20.0)

An active PR with no reviewers or @mentions could be missing even when the repository showed **All matching PRs**. That setting only filtered reviews PowerReview had already found.

- **Subscription** controls what PowerReview fetches from Azure. **All active PRs** includes unassigned work. Studio saves this rule in `powerreview.json` for all workspaces and leaves custom rules to the file's owner.
- **Inbox filter** controls what appears in this workspace. Hiding a repository keeps its subscription. Removing a subscription leaves assignments, mentions and saved reviews available.
- **New subscriptions get the next turn.** Studio still checks one subscription per project per refresh. An Inbox row marked **via subscription** tells the reader why it appeared.
