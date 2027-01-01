# PowerReviewer Studio

PowerReviewer Studio is the Windows client for PowerReview and PowerReviewer. Open an Azure Repos pull request, a local Git snapshot or a document, review it alongside your agents, and decide which drafts to publish.

## Install and start

On Windows x64, run **PowerReviewer-Studio-win-x64.msi**, then open **PowerReviewer Studio** from Start. The per-user installation goes under `%LOCALAPPDATA%\Programs\PowerReviewer Studio`. Updates use the same installer. Remove the app through **Settings → Apps**. Reviews, workspaces, and dotfiles live outside the installation directory.

For a portable copy, extract **PowerReviewer-Studio-win-x64.zip** and run `PowerReviewer.Studio.exe` in the extracted directory. Keep its companion files together. Both distributions include the .NET runtime and the UI. They use the [Evergreen WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/), included with current Windows installations. There is no local HTTP server. Node and npm are build tools, not prerequisites for the desktop interface.

The title bar and **Preferences** show the running version. From a local checkout with the published 0.20.0 payload, close any previous Studio window and run:

```powershell
.\studio\artifacts\win-x64-0.20.0\PowerReviewer.Studio.exe
```

| To use | Set up |
| --- | --- |
| Local text or Markdown notes | Open the app and press **Ctrl+K**. No login or Git checkout is needed. |
| Git comparisons and repository search | Install Git. Select a repository folder or configure a checkout in PowerReview. |
| Azure Repos | Use the same identity and `powerreview.json` as PowerReview. The usual setup is [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli-windows) and `az login`. Server collections require an explicit Azure profile. |
| PowerReviewer | Install and sign into [Copilot CLI](https://docs.github.com/copilot/how-tos/copilot-cli/set-up-copilot-cli/install-copilot-cli) (`copilot login`), or configure a trusted agent process. Studio finds it through your PATH, also when you install it while Studio is open. `COPILOT_CLI_PATH` or a profile's `copilot_path` can specify an executable outside PATH. |
| Optional research sources | Open **Connections**. Studio reads `PowerReview/connections.json` or imports global MCP definitions. Microsoft sources support silent renewal via Mofta7. |

## Your first review

1. **Inbox** opens with one sentence: who replied, what has new commits, what you haven't opened, which AI reviews are running. Each part of it filters the list. A pink dot marks a PR that wants something from you. See [Lists](#lists).
2. Click a PR to open it in a tab, or press **Ctrl+K** to paste an Azure PR URL or number (with optional `#`). Specify the organization for an ambiguous number. **Queue instead** schedules an AI review without opening the PR. For a private review, pick a file or choose staged files, the working tree, a commit or a branch/range. A working-tree review uses a temporary index; it doesn't stage edits. A range compares the merge base of the two refs with the selected head.
3. Choose the version to read on the scale under the title. See [Versions](#versions). Review progress and publication belong to the current PR.
4. Use the editor toolbar for **Side by side**, **Inline**, **Code**, wrapping and folding. A new file has nothing to compare with, so it takes the full width. Select a range or click a line number to comment or ask about it. Markdown adds **Rendered** and **Raw + rendered**. Annotations share the same source positions. Tables, tasks, quotes, fenced code and local raster images are supported. HTML is treated as text in source documents; Azure discussions and descriptions support sanitized HTML, including collapsible detail sections. Hosted images open on demand as links; relative images are read from the pinned repository or from under the document folder. Local articles are limited to 4 MB.
5. **Discuss** brings together published threads and the selected PowerReview workspace's drafts, the ones that need you first. See [Finding your next action](#finding-your-next-action). Click the body of a card or press **Alt+Down**/**Alt+Up** to move between matching comments. **Activity** lists what happened, newest first. **Details** includes the PR description, linked work items, reviewers, branch policies, workflow assessments and discarded drafts.
6. **Approve** on a draft marks it ready locally. To skip that step, check **Approve right away** beside **Save** while you write; Studio remembers it for your next comments, replies, likes and status changes. What agents draft always waits for you. You can still edit what is approved, and it stays approved. **Edited** shows the original and subsequent wording. **Unapprove** turns an approved item back into a draft. A reply, like/unlike, or thread status change is also a draft. A draft for an older version needs a place in this one before you can approve it. See [Drafts for older versions](#drafts-for-older-versions). **Submit review** lets you approve drafts and select the exact items to publish. **Vote** is independent, with approve, approve with suggestions, wait for author, reject and reset. Review the selected PR before confirming either operation.
7. Close the tab when you're done; saved drafts stay. The bookmark saves a session for later. The trash button in **Review history** removes a local session after confirmation, including Studio notes and conversations, and follows PowerReview's cleanup rules. Original files, published threads and separate PowerReviewer investigation records are retained. Local reviews have no publication or voting controls.

## Getting around

Every review opens in its own tab in the title bar, with its author's photo, and keeps its file, scroll position, filters and unfinished replies while you look at something else. Tabs come back after a restart and load when you open them. A review of a single file starts without the file list; **Show files** opens it.

| To | Use |
| --- | --- |
| Go back to where you were | **Alt+Left**, or the back button on your mouse. **Alt+Right** goes forward. |
| Switch tabs | **Ctrl+1** for the lists, **Ctrl+2** to **Ctrl+9** for reviews, **Ctrl+Tab** for the next one |
| Close a review | **Ctrl+W**, a middle click, or the × on its tab |
| Open a PR, file or Git comparison | **Ctrl+K** |
| See every shortcut | **?** |

The counter at the top right (**1 AI review running**) opens a list of AI reviews and open questions over whatever you're reading. **All AI reviews** opens the full page. A line under a tab shows the progress of its review.

### Lists

Rows are grouped by repository. **Group** changes that to author, status or no grouping. Click a column heading to sort by it, and again to reverse it. Click a group's name to fold it. Studio remembers these choices. A row keeps its place after you read it, so you find it where you left it. It moves up when something new arrives.

- **Approvals** shows each reviewer's photo with their vote on it: a check for approved, a pause sign for waiting for author, a cross for rejected. Corner brackets mark the people whose approval is required. Click it for names and branch policies.
- **Since you looked** shows replies, new versions, votes and status changes since your last visit, and the progress of a running AI review. See [What changed](#what-changed-since-you-looked).
- Point at a row for its actions, or right-click it. Under the pointer the dot becomes a checkbox for working on several PRs at once. In **Review history → Merged** you can discard several local sessions with one confirmation; items that changed or are in use are kept and listed.
- **J** and **K** move through the list, **O** or Enter opens a PR, **A** starts an AI review, **X** selects and **/** searches.

People are shown with their Azure DevOps profile photo, or their initials if they have none. People are round; teams, automation and AI are square. Photos are cached for 30 days in the workspace's `studio` folder.

### Your own pull requests

Click the status of one of your PRs, in **My pull requests** or at the top of the open review, to change it in Azure DevOps. **Publish** a draft takes one click and offers **Undo**. **Abandon** asks first, and so does **Return to draft** if the PR already has votes, because Azure clears them. **Reactivate** reopens an abandoned PR. Other people's PRs only show their status.

### Workspaces

A workspace is a separate set of saved reviews, drafts, AI reports, tabs and preferences on this computer. Most people only need `default`. Use another one to keep an experiment apart from your daily reviews. The name at the bottom left shows the current workspace and switches between them. Azure DevOps doesn't know about workspaces.

## What changed since you looked

When you return to a PR, a line under its title says what happened in the meantime: replies to you, other comments, new versions, votes, resolved and reopened discussions, likes, reviewers added or removed, and changes between draft, active, merged and abandoned. Click a phrase to go there. **3 replies to you** walks through them one by one, and **v16 → v18** shows only what changed between those versions. New replies are marked in their cards and in the file list.

**Activity** has the full list, with a line where you stopped last time. Your own actions are never listed as news. A change counts as seen when you leave the review after a few seconds, or when you click **Mark all seen**; glancing at a tab doesn't clear it. The first time Studio sees a PR it records the current state without reporting anything. Azure doesn't say who resolved or reopened a discussion, so those entries don't name anyone.

## Catching up with a pull request

When a new version was pushed since your last review, **Catch up** appears in that line, and **Activity** opens with everything that happened since, in the order it deserves your time:

- **Waiting for your answer**: replies and mentions. Answer them right there.
- **Your points**: what became of each comment you made. *Addressed*, *partly addressed* and *still applies* come only from an AI review of this very version, with its reason. *Marked resolved. Not checked* means that somebody closed the discussion on Azure, and *Its lines changed* that the text it is about is different now. Neither says that your point is settled.
- **New from the AI**: what a review of this version found.
- **What changed**: every change since then, by section in a document and by line in code.

**Start** takes you through them, and **Next** or **F8** marks one as looked at and goes on. Click a change to see it in the file, with **Before**, **After** and **Why**: the discussions on those lines. **Ask about this change** gives the agents both versions and those discussions. In a document, the question mark beside the change counter opens the same. Staying with a change for a moment counts as looking at it, and the circle beside it takes that back.

You can stop anywhere. What you looked at is kept, also when a newer version arrives in the meantime, unless its words change again. Studio stores only fingerprints for this, not the text.

**Before you approve** lists what is still open as far as Studio knows: answers, your points, changes you haven't seen, suggestions, failed checks and conflicts, and also what nobody has checked. It is a list, not advice. **Ask for a second opinion** hands it to an agent, together with what changed.

**Finish with v20** ends the review. The next one starts from there, and files you looked at completely are marked as reviewed. Voting does the same, except for the files. Nothing is sent to Azure by finishing. To compare with another version, choose it at the top. If Studio doesn't know when you were here last, it starts from the newest version you reviewed or commented on.

## Versions

The scale under the title is the life of the PR, one tick per version (iteration). Click a tick to see that version, or drag across several to compare two of them. The two lists on the left do the same: **Base → v5** shows the PR at v5, **v5 → v6** shows what changed since v5. **Return to latest** restores the current diff.

Blue bars are discussions that started on a version. A yellow square under a tick means the AI reviewed it, and a hollow one means partly. The pink stretch covers the versions pushed since you last looked. When a newer version exists, it appears in pink with **Load v19** beside it. Your view stays where it is until you load it.

Beside the scale you see where the AI review stands and who approved. Click either for details.

## Reading a whole change

Choose **All changes** in the viewer toolbar to scroll through all matching files on one page. Studio loads nearby diffs as you scroll. Each file has a sticky header with its path, added and removed line counts, review checkbox, and **Open file** action. Click the header name to collapse or expand a file. Use the file tree to jump, the filters to narrow the list, or **One file** for the focused reader. Very large files have a bounded internal viewport. Your choice is saved per workspace.

Click the AI status beside the versions for a breakdown of the loaded version. A finished PowerReviewer run is matched to the exact comparison. Partial runs, scoped runs with excluded parts, earlier results and work in progress have separate labels. The breakdown also shows PowerReview assessments, agent file checkpoints, and your own file progress. Azure votes can carry over between pushes. A vote or a discussion is evidence of activity, not proof that someone reviewed the entire iteration. **New AI results** means there is a report you haven't opened yet; clicking it opens the report.

## Reading what changed in a document

A Markdown file can show its changes where they are, in **Rendered** and in **Raw + rendered**. Choose two versions, then click **Changes** beside the view buttons. It is off until you turn it on, and Studio remembers it for that document, whichever versions you compare next.

- **Words** that are new have a green background, and removed ones are struck through in red. A rail beside the text says where something was added (green), changed (amber), moved (blue) or removed (red).
- **Lists and tables** are compared by item, row and cell. If a column is gone, the earlier table is one click away.
- **Longer removed passages** are folded to one line at their old place. Open one to read it as it was. **Comment on it**, also on removed rows and items, opens the old lines in **Side by side**.
- **Code** is compared by line. A changed diagram or picture is shown as it is now, with the previous one below it.
- **Links** with a wavy line lead somewhere else than before. Point at one to see where it went.
- In **Raw + rendered**, the source becomes a diff. Both sides scroll together, and pointing at a change on one side lights it up on the other.

**F7** and **Shift+F7** go from one change to the next, and so do the arrows at the bottom. The list beside them has all changes by section. There you choose which kinds to see, and **Fold what stayed the same** leaves only the changes and what is right around them. Changes that affect only the formatting are left out unless you ask for them. How the source is wrapped doesn't count as a change.

When you switch to other versions, the document stays at the passage you are reading. You can select, comment and ask as usual, also on words that were just added. A file that isn't in the older version is all new, so it isn't marked; **Compare v19 → v20** shows its last step instead.

## Finding your next action

On the loaded Azure comparison, **Discuss** opens on **All**: every discussion and draft, whoever wrote it. **Needs me** narrows it to what waits for your answer or decision. Either way, comments are grouped by what they need:

| Section | What it includes |
| --- | --- |
| Approved, ready to submit | What **Submit review** can send. It is always on top, however the rest is sorted. **Unapprove** takes something back. |
| People waiting for you | Replies and mentions, answers to your comments, and feedback on your own PR. |
| AI comments to decide on | Drafts your agents wrote for this version, and problems the latest review confirmed without writing a draft. **Draft** turns one of those into a comment. |
| Discussions to settle | Recommended replies, likes and status changes, and discussions that need your judgment. A thread marked Fixed can still have a reopen recommendation. |
| Your drafts | What you wrote and haven't approved. |
| From earlier versions | Drafts for an older version that still matter. See [Drafts for older versions](#drafts-for-older-versions). |
| Waiting on others | Conversations waiting for a response and discussions already represented by a local draft. |
| Done | Addressed or closed discussions without outstanding work, plus items you have marked reviewed. |
| Snoozed | Reminders for later. Use **Restore** to bring one back early. |
| Set aside | Drafts for an older version with nothing left to say. |

Click a heading to fold it. **Snoozed** and **Set aside** start folded, and Studio remembers your choices. Within a section, the most serious comments come first. Studio reads the severity from the review, or from labels such as `bug:`, `suggestion:` and `[High]`.

**A discussion is one card.** It has every message, and what is prepared for it: your unpublished answer at the end, a proposed like under the message it is for, and a proposed new status. Each part has its own **Approve**, **Unapprove**, **Edit** and **Discard**. A filter finds discussions; it never leaves out what the others said.

**Change the order** with the sort control: **Most relevant** (these sections), **Severity**, **Place in the code** or **Newest**. The default for new workspaces is in **Preferences → Startup & paths**.

**Listen to someone** by clicking a face above the list: a colleague, yourself, PowerReviewer or one of your agents. Click more faces to add them, or the same one to let go. The button beside the faces lists everyone with their number of comments, and also filters by AI review and by the specialist that found a problem. An agent keeps its own name even when its words were posted from someone's account. Studio recognizes it by its local draft or by a hidden `<!-- powerreview-agent: NAME -->` line at the start of the comment.

**This file** leaves out the other files. The filter button has narrower views, such as **To me**, **My resolved**, **Won’t fix** and **Assessment issues**: invalid citations, unmatched source or incomplete reassessments, which are separate from the Azure status.

### Drafts for older versions

A push outdates every draft on the files it changes, even where the lines themselves are the same. Studio sorts out what became of them:

- If a later AI review checked the point again, the card says what it found. Drafts that are fixed, no longer relevant, already discussed, or said again by a newer draft move to **Set aside**, each with its reason. **Discard all** removes them together, with **Undo**. Nothing is discarded by itself.
- For the others, Studio looks for the same passage in the current version and gives the draft a dashed number there. **Keep it there** attaches the draft to the unchanged text, and **Keep all** does so for every one of them. If the text changed, **Move it there** accepts the closest passage. You can always select a different passage and choose **Move it to the selected text**.
- **Read it on v2** opens the version the comment was written on.

Moving a draft never approves it.

### Putting comments away

**Mark reviewed** (the double check at the bottom of a card) hides an item locally until the discussion, relevant code or assessment changes. The alarm clock lets you defer it for one hour or until 9 AM tomorrow. In a discussion it covers what is prepared for it as well. Restore a mark under **Done**. These choices are stored with the workspace layout, separately from file progress, unread acknowledgments and approvals. **Draft reopen** and similar shortcuts create local proposals; review and submit them explicitly.

Studio checks saved citations against the pinned source when an older assessment was downgraded for citation formatting. A recovered opinion is marked **Rechecked against the saved snapshot**. Inspect the file-and-line link for its source. The original report, receipts and drafts remain historical records.

## Working at a line

- **Find** with **Ctrl+F** or the magnifier. Select Source, Original or Rendered, use Enter/Shift+Enter to move through matches, and Esc to close. Rendered search works across inline formatting.
- **My comments** includes your published comments and replies and personal drafts in any state. **My threads** is for threads you started. Use the external-link icon next to a published comment or reply to open its Azure discussion.
- **Written on v4** means the source position is from another iteration and Studio cannot confirm a matching position here. It says nothing about the validity of the comment or the presence of unread replies. **Read it on v4** shows the original lines. **Fixed**, **Active**, and other thread statuses reflect the last Azure sync. Open the PowerReviewer disclosure on the card to see the latest matching assessment for the thread; **Thread changed** identifies an earlier exchange.
- **Ask about thread** includes the opening concern, replies, current status and selected code version. Expand **Review context & choose focus** to inspect the transcript and focus one reply, or use **Ask about reply** directly. A long exchange may be abbreviated; the opening, focused message and newest reply take priority. Suggested questions fill the input for editing. Sending a question starts a private conversation, [answered in the background](#talking-with-agents).
- **Mention someone** by typing `@` and choosing a PR participant. For other people, type two or more characters and click **Search organization** (Azure DevOps Services, with directory read access). Use the arrow keys and Enter or Tab. A selected name is stored as Azure's `@<identity-id>` and displayed by name. Unresolved identities show their identifier on hover.
- **Find the words a comment is about**: point at a card and a line runs from it to the text. If the text is out of view, the line ends in a marker that says whether it's above, below or in another file, and the file lights up in the list. Pointing at the text highlights its card in return.
- **See that there was a comment**: comments that are done, snoozed or not in your list leave a small empty mark beside their lines, round for people and square for machines. Point at it to see whose it is and why it is quiet, click it to read the discussion. That changes neither your filter nor your marks. A tick on a number means approved and not submitted yet.
- **Read a thread in the text**: click its number to open the discussion right below its line, and click again to put it back in the panel. **Show in the text** on a card does the same. Raw and rendered text both show it, and what you type in one appears in the other. This works in every comment layout and leaves the panel as it is. A comment you write in the text stays there when you save, approve and submit it.
- **Know who wrote what**: the marker number matches the card. Round markers are people, square ones are machines. White (black on Paper) is you, blue is another person, yellow is PowerReviewer, pale yellow another AI agent and grey automation. **Authors** at the bottom of the code shows the key. Old snapshots can have unknown authors. Refreshing the PR retrieves tracked positions and identity metadata from Azure.
- **Jump to code**: click a card, its file and line link, or focus the card and press Enter. Studio opens the target file and reveals the range on the correct side of the comparison. Buttons, links, and text selection inside a card keep their normal behavior.
- **See pictures and recordings**: pictures attached to the pull request are shown in the comments. Click one to enlarge it, and again for its own size. Links to MP4 and MOV files play in Studio if Windows can decode them; other files open in your browser. **Details → Attached files** lists everything on the pull request. Pictures from other websites are never loaded, only linked.
- **Inspect code**: snippets in comments and evidence use the fence language or the associated file type for syntax highlighting. Use **Copy**, wrap, **Expand** or the line-count control. Expanded snippets open in a resizable read-only editor with **Find**. **Compare** on an anchored suggestion shows the current lines and proposed replacement side by side.
- **Choose where comments live** with the **Arrange comments** button above them. This is separate from the code diff mode. They can start **In the panel**, **In the text**, **Floating** in a stack you can move, or as **Numbers only**, which hides a comment until you click its number. A `+` groups discussions at the same location. The same panel puts all the listed comments **in the text** or **floating** at once, and has **Reset layout** for this file and panel.
- **Choose how much you see** in the same place: **Whole**, **Short** (who, how it stands and the first words) or **One line**. In a list of short comments the one you click opens and closes again when you go on, unless you are writing in it. The **−** on a card makes a single one smaller. A dashed line in the list is not a small comment: it stands for one that is now **In the text** or **Floating**, and a click brings it back.
- **Lift a comment off the panel** by dragging its grip or clicking **Float comment**. A line runs from the note to its place in the text. On a page with raw and rendered text it points into whichever half the note covers, and stays there while you scroll. A note leaves with its line when you scroll past it. A small numbered marker at the edge shows which way it went; click it to go back. To keep a note in view, pin it with **Keep in view**: its line then points to where the text is. A note you're writing in never disappears. **Return to panel** puts it back.
- **Resize anything** by dragging the divider between two panes: files, code, comments, and raw and rendered text. The arrow keys move a focused divider. Double-click to reset it.
- **Resume reading**: pane sizes, visibility, layout and file scope are workspace choices. Studio also remembers selected files, reader modes, scroll positions, discussion placements, the size of single cards and reply expansion by review and comparison. Discuss and individual Agent runs have separate arrangements. Layout files contain identifiers and display settings, not comment bodies, and do not change the review revision.
- **Write at the source**: click the gutter **+** or the line number for a whole-line draft. Selecting text puts **Comment** and **Ask** by the selection. In the source editor, **Ctrl+Enter** opens a draft on the selection or current line. In the composer it saves the draft. **Esc** cancels, and **Undo** in the message at the bottom brings your text back. **Note** creates a private document annotation. A comment you started stays with its file while you read something else, and a pen marks the file. It is only in memory until you save it as a draft, so closing Studio discards it.
- **Copy code**: select it and press **Ctrl+C**, or click the copy button beside the selection. It works as long as the lines are highlighted, also while you write a comment or a question about them. The right mouse button offers the same for the selection, for any other line and for removed lines, and can copy the code together with its file and lines, or a link to it in Azure DevOps.
- **Markdown**: in **Raw + rendered**, scroll either pane to drive the other. The mapping follows source locations through headings, tables and wrapped lines. **Rendered** and **Raw** can also be read independently. After a link to another section, **Back to where you were**, the back button of your mouse or **Alt+Left** returns to the exact place. Forward works too, and after the last jump Back leaves the review as usual.
- **Your review**: check **Reviewed** in the viewer or use the checkbox beside a file. The file filter offers **Unreviewed** and **Changed since review**. When a reviewed file changes, open the comparison link in the banner to compare it to the version you checked. Return to the latest comparison before marking it again. Personal checkpoints and agent coverage are separate.

### Writing a comment

Nothing here changes your text by itself. You pick what you want, and **Ctrl+Z** takes it back.

- **Typos** get a wavy line. Right-click one, or press **Ctrl+.**, for corrections. **Fix all** takes the best guess for each. The text doesn't leave this computer: Studio uses the dictionaries of Windows. It doesn't question code, paths, links, people or names that occur in the files you opened. **Add to your dictionary** teaches Studio a word; other programs don't learn it.
- **Names** from the code and the files of the review are offered while you type, in backticks as soon as you take one. So are labels such as `nit:` at the start of a line, and your own snippets. **Tab** takes the suggestion, **Esc** hides it, and **Enter** still ends the line. `gba` finds `GetBlobsAsync`. **Ctrl+Space** asks for suggestions at any time.
- **Paraphrase** lets an AI reword what you wrote. It keeps what you mean and how you say it, and shows each change next to your text until you choose **Use it**. The arrow beside it offers other ways: only fix mistakes, clearer, shorter, more diplomatic, more direct, or whatever you ask for. Select a part to reword only that. People, links and blocks of code stay as they are, and the model never sees people or links. If a question turned into a statement, a "not" or a "maybe" went missing or a number changed, Studio points it out.
- **Finish my sentence** is behind the same arrow, or **Ctrl+Shift+Space**. The AI's idea appears in grey, and **Tab** takes it. **Preferences → Writing** can offer it whenever you pause. That is off by default, because each pause then asks your model.

- **Pictures and files**: paste a screenshot, drop files on the box, or use the paper clip. They are shown below the text, where you can look at them or take them out. They stay on this computer until you submit the comment, and the submission says how many files go along. Azure DevOps takes PNG, JPEG, GIF, MP4, MOV, PDF, Office files, ZIP, TXT, CSV and MD; Studio allows up to 25 MB each. If Azure refuses a file, the comment stays an approved draft and you see why. A file that was sent before its comment failed is used again, not sent twice. A comment with files can only be submitted from Studio, not from the PowerReview CLI.

You can type on while the AI works. **Preferences → Writing** has the languages, your dictionary, snippets and the model for all this. Paraphrasing uses the model of your review profile at the model's own default reasoning unless you choose something else.

## Dismissing a PR

Archive a row in **Inbox** with its archive icon or **E**, or select several PRs and choose **Dismiss from inbox**. This saves a workspace preference without changing your Azure assignment, drafts or bookmarks. **Dismissed → Restore to inbox** reverses it. A new personal @mention or a new direct reviewer assignment brings the PR back on discovery. An existing assignment, an old mention, a team assignment, new commits or ordinary replies won't. You can still open it with **Ctrl+K**. Repository visibility applies even to restored PRs.

## Choosing inbox repositories

Click **Manage** next to **Repositories** in the sidebar, or open **Preferences → Inbox repositories**. Each repository has two choices:

- **Subscription** controls which PRs PowerReview looks for across workspaces. With **No subscription**, you can still see assignments to you and your teams, personal @mentions and saved reviews. Choose **All active PRs** to include unassigned PRs. If the repository is missing, click **Subscribe by name**, enter the Azure project and exact repository name, then click **Subscribe**.
- **Inbox filter** controls which of those results and saved reviews appear in this workspace. Choose **No filter** to see them all. Your own PRs appear in **My pull requests**. If you limited the workspace to specific Azure projects, click **Add project** beside an out-of-scope subscription to include it here.

Click **Save preferences**. Studio checks one subscription per project per refresh, starting with newly added subscriptions. If you use manual refresh, press **F5** in the Inbox. **Via subscription** beside a PR number means the subscription alone brought it into the Inbox.

Studio saves subscriptions in `powerreview.json` under `discovery.repositories` with `scope: "all"`. They're shared with the CLI and other PowerReview clients. Choose **No subscription** to remove the rule. Studio shows custom and disabled rules as read-only; edit those in [powerreview.json](../doc/discovery.md#configuration).

| Inbox filter | What appears |
| --- | --- |
| **No filter** (`all`) | All discovered PRs and eligible saved reviews, including team assignments. |
| **Direct assignments & mentions** (`direct`) | Individual assignments of any origin and personal @mentions. |
| **Personal requests** (`personal`) | A personal @mention or an individual addition attributed to a person in Azure's reviewer history. |
| **Mentions only** (`mentions`) | Personal @mentions. |
| **Hidden** (`hidden`) | No Inbox entries, including required reviews and unread replies. |

Azure's required/optional flag does not say who assigned you. Studio uses the reviewer-change events already retrieved with discussions. An incomplete event, missing identity or unverified assignment can leave the origin **unknown**. Turn on **Include unverified direct assignments in Personal requests** to include those as well. Known automated additions still need a mention under this policy.

By default, new repositories appear automatically. To see only a few, choose **Hide all**, then select a filter for the ones you want or use **Show by name**. **Show all** clears the filters. Both buttons keep your subscriptions. Filters apply to this workspace's Inbox, its counts and repository shortcuts. **Ctrl+K** opens or queues any PR by URL or number. **My pull requests**, **Saved**, **Review history** and **AI reviews** remain available.

### Azure traffic

The open, active Azure PR has its own schedule: discussions every 60 seconds, votes, status and iterations every 180 seconds. These checks pause while the window is hidden or unfocused, a dialog is open, or Azure requests a pause. The dot at the top of the review shows whether its data is **Live**, **Cached** or **Throttled** and how old it is; click it or press **F5** to refresh. News appears in the line under the title and in **Activity**. New iterations appear as **Load vN**. The source stays on the current comparison until you load the update. Neither polling nor refreshing submits feedback.

**Preferences → Workspace** shows this instance's Azure REST request totals, PR searches, discussion reads, writes and throttle signals. Scheduled inbox refresh pauses when Studio is unfocused, in a review or running jobs. A refresh checks authored and directly assigned PRs, rotating through up to two teams and one subscription per project. Results outside the current batch remain cached. Periodic mention sweeps, older-session checks and iteration lookups use small batches. On service pressure, background reads pause for at least five minutes. The service's Retry-After instructions also apply to subsequent interactive requests. Set all three refresh intervals to 0 for manual updates only.

## Working with PowerReviewer

Choose **Run AI review** in a PR, or point at a row and click the PowerReviewer mark. With **Automatic**, the adaptive planner chooses investigations and specialists based on the change. You can also select an investigation depth, customize the run, and choose what Studio saves. A completed collaborative baseline can be used to re-review subsequent changes. **AI reviews** processes different subjects concurrently and serializes work on the same subject within the workspace. Cancel, retry or open a review while other work proceeds. Keep Studio open for background work. Waiting jobs are persisted. Review interrupted work before retrying it.

### Following a review

A running review is visible everywhere you might look: in the PR beside the approvals, in its row in the lists, as a line under its tab, and in the counter in the title bar. All of them update on their own.

When it finishes, its PR rises to the top of the list with **Needs attention** sorting, and the Windows taskbar icon gets a check mark. Select **AI ready** to filter the list. **New AI results** and **View results** open the report in **Agent** and mark it seen after it loads. **Mark seen** is also available manually. Progress shows when the review ran and which iteration it inspected. Older results and partial reviews are labelled separately.

In **AI reviews**, choose **Open PR** to enter the review, **View results** for that particular report, or the external-link button for Azure DevOps. The **Agent** run picker also includes earlier reviews. Check the coverage and any limitations, especially for partial reviews.

### Running a review with Studio closed

The distribution includes `PowerReviewer.exe`. Run it in PowerShell from the application directory with a full Azure PR URL. Use the same workspace and PowerReview data directory as Studio:

```powershell
.\PowerReviewer.exe review 'https://dev.azure.com/contoso/Commerce/_git/Orders/pullrequest/123' --workspace default --drafts --progress
```

Keep the CLI process running until it finishes. Open Studio during the run or afterwards. **AI reviews** shows the external run's status, progress and results. For a PR in the inbox, its finished report gets the same **AI ready** treatment as a Studio review. Local Git comparisons and local article reviews are listed too. Plans and private conversations are omitted.

`--drafts` prepares local drafts and an assessment. Use `--report-only` for a private report. The CLI uses `powerreviewer.json` and its configured source permissions; pass `--config <path>` if you selected a custom file in Studio. The CLI owns execution and its own concurrency. Use `PowerReviewer.exe status`, `cancel` or `resume` followed by the run ID and `--workspace <name>` to manage external runs. Closing Studio during a Studio-launched review can interrupt it.

### Choosing a review

**Investigation depth** controls extra investigation. All three settings retain coverage checks, a whole-change pass and verification. Depth does not set a comment quota or increase the time or call limits.

| Depth | What changes |
| --- | --- |
| Focused | Prioritize direct risks. Keep planned specialists and skip additional delegated branches. |
| Automatic (default) | Adapt the work to the risk and let agents request targeted help. |
| Deep | Add an independent pass looking for counterexamples, failure paths and incorrect assumptions. |

**Customize this run** exposes model, effort, specialists and any additional named base settings you have configured. A base supplies defaults for tools, model, limits and planning. All matching repository rules apply on top, in order, including when you choose a different base. The run dialog shows the effective settings and matched rule names for a known subject. For unopened PRs and multi-selection, Studio resolves the rules individually when each review opens. Explicit run overrides apply last, subject to tool permissions. See [configuration and rules](../harness/README.md#profiles-context-and-capabilities) and [the example](../harness/examples/powerreviewer.json).

| What to save | Use prior feedback | Report in Agent | PowerReview assessment | Editable drafts |
| --- | --- | --- | --- | --- |
| Assessment + drafts | Yes | Yes | Yes | Eligible feedback |
| Assessment only | Yes | Yes | Yes | No |
| Report only | Yes | Yes | No | No |
| Independent review | No | Yes | No | No |

An assessment records the verdict, coverage and counts for that comparison. Only explicit submission publishes feedback to Azure.

- **My discussions**: during a collaborative PR review, PowerReviewer compares your published feedback and the subsequent conversation to the current snapshot. Check the verdicts under **Agent**. A resolved thread can still be flagged as unresolved in code. **Assessment and drafts** stages eligible replies, reopen/resolve/close actions and likes as separate suggestions. Review their evidence and approve or discard each one. Only explicitly selected, approved actions are applied by **Submit review**. If the discussion or revision changes, reassess it. Independent reviews skip discussions.
- **Earlier findings**: a new review of the same PR also rechecks what an earlier one confirmed and whatever became feedback. It skips unconfirmed leads, comments you discarded and findings you rated incorrect, duplicate or unnecessary. A draft for an older version that was never published doesn't count as feedback: if its problem is confirmed again, you get a new draft on the current lines. These checks and the ones on your discussions stop shortly before the time limit, so a review that has verified its findings always saves its report. Skipped checks are listed in the report.
- **Time limits** also lets you set agent and tool call allowances separately. New reviews default to 256 agent calls and 512 tool calls across all attempts. The optional **Large review** preset raises these to at least 512/1024. Resuming a run retains its original cumulative allowances. More calls can increase costs. Report limitations include the reason a stage stopped; partial coverage is flagged even if confirmed findings exist. Documented Azure delay and backoff time is credited to the overall clock up to 25% of the budget or 15 minutes, whichever is smaller.
- **Adaptive** is the default strategy. It groups related behavior across files and selects useful specialties. A single-part change can skip the planner. The configuration still accepts `related` for deterministic grouping and `whole_only` for a bounded overview. Earlier queue entries retain their choices.
- **Specialist** can request multiple additional focused passes. Automatic planning can choose correctness, performance, compatibility and tests without running every specialist. Each investigation (a “slice”) is a focused question about one or more parts of a change. A single file can have several investigations and a single investigation can span several files.
- **Model** searches the model catalog from your configured Copilot CLI. The default is `gpt-6.3-astra`. The picker displays context, output and reasoning capabilities when the runtime advertises them. The profile can set a default `effort`, such as `xhigh`. Selecting Auto explicitly lets Copilot decide its own reasoning. Context size is separate from execution time and the harness input budget.
- **Time limits** starts with the selected profile's `budget` in `powerreviewer.json`. Standard defaults are `seconds: 7200` (two hours overall), `agent_seconds: 2400` (40 minutes per agent attempt), and `parallelism: 3`. The assignment clock starts when a slot opens. Independent work can overlap; queued work, retries and dependent stages still share the overall deadline. Override the times in minutes for one run or reset them to the profile limits. Set simultaneous PRs separately in Preferences. See [review timing and service timeouts](../harness/README.md#review-timing-and-concurrency).
- **Assessment and drafts** records the outcome and creates local drafts for verified, shareable findings. By default new finding drafts require at least medium severity and 75% confidence. Duplicate recommendations are consolidated and lower-priority details stay in Agent. Discussion follow-ups have their own evidence checks. None of the output options posts comments or casts a vote.

Click a running review, in the PR or in **AI reviews**, to see the current stage, elapsed time, budget, investigation topics and locations, agent and tool counts, retries and connection issues. An explicit cancellation, a timeout and an interrupted run have separate labels. The progress count describes investigations, not verification or delivery. A run without a report does not establish that the code has no issues.

### Recovering an interrupted review

Click **Resume / retry…** in the PR or in **AI reviews**. Studio checks the workspace, saved snapshot, original reviewer configuration and completed steps before offering recovery.

- **Resume review** keeps the run ID, original model, effort and pinned inputs. Completed matching steps are restored. Unfinished work restarts at the assignment boundary, not in the middle of a model response. If the only remaining step is saving feedback, the harness reuses the frozen payload and execution identity. The progress panel shows the attempt number and actual restored count.
- Each resume starts a fresh clock. Expand **New time allowance** to adjust both deadlines. Time spent waiting between attempts is excluded. Agent, tool and experiment limits remain cumulative across the run. You can raise `budget` limits, including `parallelism`, in `powerreviewer.json` after a timeout and still resume: the run keeps its original call allowances and uses the new times and parallelism. Changing the model, prompts or research sources requires a new review.
- **Retry with settings** opens a new review prefilled with the previous choices. **Start fresh** opens a new review with your current defaults. Use these if the PR changed, no work was saved, or you want to switch models. A resume never silently switches to a fresh run.

Open **Agent** to select a run, inspect findings and evidence, and rate individual findings. To revisit a pre-existing evaluation, select its workspace, then **Review history → PR → Agent**. 

**Evidence** shows each thing an agent looked at as what it is: code with line numbers, opened at the cited lines; changed lines as a diff; search results by file; documentation as text; tables, pictures and frames from recordings; other data as readable, foldable JSON; and [checks](#checks) with their program and output. **{ }** switches to the record behind it. A recording timestamp or page heading is shown when an exact deep link isn't available.

### Talking with agents

Ask about a line, a comment, the whole pull request, or something that has nothing to do with a review. Conversations are private. Nothing in them is ever posted to Azure.

| To talk about | Use |
| --- | --- |
| Selected code or text | **Ask**, or **Ctrl+I**. The arrow beside it explores an idea, asks something general, or adds the code to a conversation you already have. |
| A comment or a reply | **Ask** on its card |
| The whole review | **Ask PowerReviewer** above the discussions, and **+** for another conversation |
| Anything else | **Conversations** in the lists on the left |

**How they think.** Choose it below your question. It can change from one question to the next.

- **Explore** weighs options and says what each would cost. The review starts out of sight, so nobody goes looking for defects.
- **Investigate** looks before it answers: it reads the code and its callers, and tests a claim if that settles it.
- **Challenge** tries to prove wrong what was said so far. If it holds, you hear that as well.

**Who answers.** With **Auto**, PowerReviewer leads when the review is in sight, the Generalist when it isn't, and the Challenger when you want to be challenged. The leader asks other agents when their speciality could change the answer: Researcher, Architect, Correctness, Performance, Compatibility, Tests, Editor, or one from your own profile. You see whom it asked, for what, and what each of them said. To ask one of them directly, click the name below your question or type **@**. That agent answers alone unless you check **May ask other agents**. Everybody knows who said what before, so you can switch at any time and come back. For a PowerReviewer finding or its draft, **Original** answers from the version and the role that raised it.

**What they see.** The chips above your question show it, and the × takes something out of sight. Paste, drop or attach pictures and text files. They stay on the table for the rest of the conversation.

**When an agent needs you,** its question hangs from the end of its answer. Click a suggestion, press **Alt+1** to **Alt+6**, or answer in your own words. Until then the first line on Home says so, and so do the review's tab, the title bar, the taskbar, the top of the review, the file and the line. **Later** keeps the question but stops the reminders, and × lets it go.

**Where it is.** A conversation is docked beside the code, floats over it, or takes the whole desk. The buttons at its top move it, with everything you typed and attached. **Preferences → Conversations** decides where new ones open. A sign beside the line numbers marks code you have talked about.

Answers are written in the background, so ask and keep reading.

- **Ask several things at once.** Questions in one conversation wait in line, and each one knows the answers before it. Different conversations are answered at the same time, three by default. Change that with **Questions answered at once** in **Preferences → Workspace**.
- **See where they stand.** The chip beside the AI status at the top sums up this review: who needs you, what is being answered, what came back and what got no answer. The comment has the same in a strip across its top and as a dot on its number in the text. Answers and failures stay marked until you have seen them, even after a restart.
- **Change your mind.** **Stop** ends an answer. **Take it back** removes a question that is still waiting and puts it back into the box. A question without an answer keeps the reason and a **Try again** button.
- **Go from there.** Under an answer, **Draft comment** [turns it into a comment](#from-a-conversation-to-a-comment), **Challenge** gets the other side, **Check against the PR** holds an idea against the code, and the branch sign starts a second conversation from that point. If an agent proposes a wording, preview it and apply it yourself.
- **Rely on what you saw.** A question is about the code and the discussion as they were when you asked it. If the pull request changes later, the conversation offers to go on with the new version and finds your lines again by their text.

**Keeping track.** An agent gives each conversation a name, and you can change it. **What we know** is a short list the agents keep and read before they answer. Correct it, and they go by your version. The **…** menu pins a conversation, settles it, copies it as Markdown or deletes it. The search looks through everything that was said. Text you typed and didn't send is still there after a restart.

**What came of it.** **… → Write down what came of it** keeps the result where the conversation ended and shows it in the lists, so you don't have to read it all again in a month. Write it yourself, or let an agent sum it up and correct it. If you go on later, new messages follow after it.

**Pictures in answers.** Agents can answer with tables, charts and diagrams. A stamp on each chart says whether its numbers were **Measured**, **Estimated**, or an **Example**. If an agent calls something measured without a record of it, the stamp says **Source missing**. Flowcharts, sequence diagrams and state diagrams in `mermaid` blocks are also drawn in comments and documents. Other kinds are shown as text.

Keep Studio open until the answers are there. Closing it interrupts them, and the conversation says so.

#### From a conversation to a comment

**Draft comment** under an answer has it written as a comment. Usually **Write it** is all you need. The text opens in the usual box at its place, you change it, and nothing is saved before you do that.

- **Where it goes:** the lines you talked about, lines the answer names, the lines you have selected now, the file, or the whole pull request. In a discussion it can be a reply, and a draft can get a new wording.
- **Form:** **What fits** asks if something is open, raises a concern if something breaks, and makes a suggestion if there is a better way. Or decide yourself. A suggestion for exactly these lines can be a block that the author applies with one click.
- **Tone:** **My voice** learns from comments you wrote yourself, never from those an agent posted for you. **Short**, **Diplomatic** and **Direct** do what they say. Studio remembers the tone.
- Select a part of the answer first, and the comment is only about that part. Add anything it should or shouldn't say in your own words.

You sign it, so the writer gets no freedom with facts. It writes in your name and mentions neither the conversation nor an agent. A name, a number or a link that nobody mentioned, or a sentence that says you tested something, sends it back to write again. What it couldn't resolve is listed below the text, and so are sources that others may not be able to open. That is a safety net, not a guarantee: read it before you save it.

If the pull request moved on meanwhile, Studio finds the lines by their text. **Check it against v5 first** lets the agents look at the new code before you write about it. You can go on typing while the text is being written. If you do, it waits until you ask for it.

The comment and its conversation stay linked. **From “…”** on its card leads back to why you wrote it, also after it is published. Only you see that.

### Checks

Agents can test a claim by writing a small program and running it when the result could change their conclusion. They choose the language closest to what is in question, from those installed here: C# (.NET SDK 10 or later), PowerShell, Python and JavaScript (Node.js). When you run a review, this is **Let agents test a claim by running a small program**. In a conversation, **Checks** is behind the name of whoever answers: **When they help**, **Run one for the next answer**, or **None**.

Every check has its own line under the answer, whether the agent mentions it or not. It opens the program, what it was meant to show and what it printed.

| Outcome | What it means |
| --- | --- |
| Ran successfully | The program finished. What it printed is the result. |
| Ended with an error | It ran and then failed. That can be the result, or a mistake in the check. |
| Couldn't run | A package it needs isn't available here. This says nothing about the claim. |
| Didn't compile / Didn't start | The program has a mistake or Windows couldn't start it, so the claim wasn't tested. |
| Ran out of time | It was still running at the time limit. You see what it had printed. |

- **Packages** come from this computer first, then from the sources in your own NuGet settings. A source that is blocked or wants a sign-in is skipped, so an unreachable nuget.org doesn't get in the way of the others.
- **Protection**: Windows refuses these programs any change outside their own temporary folder, including your files, registry, PATH and clipboard. The one exception is a corner it keeps open for programs like these: `AppData\LocalLow` and `Software\AppDataLow` in your registry. No window of theirs appears on your screen. They can still read what you can read and use the network. PowerReview's configured `test_command` and your own repository recipes run without this protection, because you wrote them. Whatever any of them leaves running ends with it. Configured containers keep their own recipes and role restrictions.
- **Settings**: turn all of it off under **Preferences → Workspace**, or choose the languages with [`check_languages`](../harness/README.md#experiments-and-playground).

Versions up to 0.12.0 left an entry in your Windows PATH for every experiment. Enough of them make Explorer stop passing your own folders to the programs it starts, and then Copilot and other tools seem to be missing. If Studio finds such entries at start, it offers to remove them. Nothing else in the PATH changes, and a copy of it is saved in `%LOCALAPPDATA%\PowerReviewer` first. Restart programs that couldn't find their tools afterwards.

## Configuration and connections

Studio looks for `studio.json` beside `powerreview.json` and `powerreviewer.json` in `%XDG_CONFIG_HOME%\PowerReview` or `%APPDATA%\PowerReview`. No Studio file is required. Copy `studio.example.json` there if you want to set defaults. `--config <file>` or `POWERREVIEW_STUDIO_CONFIG` selects another Studio file. `--workspace <name>` selects a workspace. For example:

```powershell
.\PowerReviewer.Studio.exe --workspace experiments
```

All `studio.json` fields can be set from **Preferences**. The **Startup & paths** tab manages the default workspace, reviewer configuration, research connection catalog and repository mappings. Select **Save all tabs as startup defaults in studio.json** to write the complete file as formatted JSON. Paths and startup workspace apply at the next launch. Ordinary preferences apply to this workspace without writing dotfiles. [Repository subscription changes](#choosing-inbox-repositories) always go to `powerreview.json`.

- `projects`: Azure `organization/project` strings or `https://server/collection/project`. Empty uses PowerReview profiles, subscriptions and existing sessions. Add a project in Preferences if your inbox is empty on a new machine.
- `inbox_repositories`: Use `{"exclude": ["contoso/Commerce/Inventory"]}` to hide listed repositories, or `{"include": ["contoso/Commerce/Orders"]}` to show only those listed. Keys are case-insensitive `organization/project/repository` names (or `https://server/collection/project/repository`). Default: `{"exclude": []}`. A `policies` map overrides the list for individual repositories. For example, `{"include": [], "policies": {"contoso/Commerce/Orders": "personal", "contoso/Commerce/Inventory": "mentions"}, "include_unknown": false}` hides all other repositories.
- `repositories`: PowerReview repository keys to checkout paths. Optional `reviewer_config` and `open_code_config` select explicit files. Paths in `studio.json` are relative to its directory.
- `refresh_minutes`: 0 for manual inbox refresh or up to 1440. **F5** refreshes the visible inbox or review. `concurrency`: 1–12 simultaneous subjects per workspace. `theme`: `dark` (Pine), `graphite`, `wine` or `light` (Paper). **Preferences → Appearance** previews each one before you save. Preferences saved in the UI override these defaults per workspace.
- `discussion_seconds` (30–86400) and `metadata_seconds` (60–86400): independent open-PR intervals. Set either to 0 to disable it. Existing manual-only workspaces (`refresh_minutes: 0`) inherit 0 for both unless explicitly configured. Set all three intervals to 0 for fully manual refresh.
- `comment_layout`: `sidebar`, `inline`, `floating` or `markers`. The older `mixed` means `sidebar`. `comment_sort`: `relevance`, `severity`, `place` or `newest`. `current_file_only`: `true` to start filtered to the current file. Choose defaults in **Startup & paths**. Saved workspace arrangements take precedence.
- `continuous_changes`: `true` to start PR and Git comparisons in **All changes**. The default is `false` (**One file**).
- `writing`: help while you write a comment. All fields are optional.
  - `approve_on_save`: `true` approves your own comments, replies, likes and status changes as soon as you save them. The default is `false`. Nothing is sent to Azure before **Submit review** either way.
  - `spelling`: underline typos, `true` by default. `languages` lists what to check, such as `["en-US", "he-IL"]`. Without it, Studio takes the language of Windows, English, and one for each other writing system Windows has a dictionary for. A word is fine if one of them knows it.
  - `completion`: offer names, files, labels and snippets while you type, `true` by default. `snippets` maps short names to texts: `{"tests": "Could you add a test for this?"}`.
  - `continuation`: `true` asks the AI how a sentence could go on whenever you pause. The default is `false`.
  - `model` and `effort`: what paraphrases, finishes sentences and writes comments from conversations. Without them, it is the model of the review profile at its default reasoning.
- `conversations`: how [conversations](#talking-with-agents) start. All fields are optional, and each conversation can differ.
  - `layout`: `docked` beside the code (the default), `floating` over it, or `expanded` over the whole review.
  - `team`: `true` lets whoever answers ask other agents. That is the default.
  - `model` and `effort`: what answers. Without them, it is the model and the reasoning of the review profile.
- `question_concurrency`: 1–8 questions answered at the same time, 3 by default. Questions in one conversation always follow each other.
- `local_experiments`: `true` by default. Set to `false` to turn off [checks](#checks) and other local recipes for Studio reviews and Ask. The CLI reads `powerreviewer.json` independently.
- `connections`: enabled research sources. Studio reads `mcp.servers` definitions from `PowerReview/connections.json` next to the other dotfiles, falling back to global `opencode/opencode.json` (or `.jsonc`). Explicit `open_code_config` or `POWERREVIEWER_OPENCODE_CONFIG` paths take precedence. OpenCode need not be installed or running. Studio supports `{env:NAME}` and does not load a PR checkout's connector configuration. A reviewer's `open_code_servers` can further limit the selection. `[]` disables imported tools.

Studio has its own enablement and sign-in. In **Connections** choose sources, use **Sign in** to authorize the Microsoft services (calendar, enghub, m365-copilot, mail, me, teams, workiq-remote), and **Test** for zakira-recall and zakira-replay. This works independently of OpenCode's `disabled` flag and credential store. The Entra definitions need a public client, loopback redirect, scope, authority metadata URL and the tenant environment variables in your global configuration. Mofta7.Core coordinates account-bound silent renewals between jobs on the same target. PowerReviewer CLI and Studio retain their existing OS-protected MSAL persistence. Only explicit sign-in opens a browser. Review setup checks enabled research catalogs and flags missing definitions, failed probes and required sign-ins. Warnings stay attached to the queue entry. The configured Zakira commands may require `dnx`, their own media/browser dependencies, and a Node executable on PATH if their Playwright driver has no embedded Node.

**Connections → Test** runs a full catalog check. A short preflight that runs out of time leaves a source unverified. For a compatible single-backend EngHub proxy registration, Studio reads the public client configuration and connects directly to `mcp.eng.ms` through Mofta7. Custom proxies keep their original transport. Configured programs manage their own sign-in. Studio honors `timeout.startup` and `timeout.catalog` in milliseconds on the server definition, then the global `mcp.timeout` settings, then PowerReviewer's catalog timeout. The preflight and review deadlines still apply.

Agents see a filtered research catalog. Tool observations from imported sources are marked private and findings based on them are withheld from automatic draft delivery. **Private** means excluded from automatic publication, not offline: requests can send review context to your configured model and selected services. Check proposed wording before posting. Session files, private chats, snapshots, and run evidence may include sensitive content. They use the PowerReview data directory (`data_dir`, `%XDG_DATA_HOME%\PowerReview`, or `%LOCALAPPDATA%\PowerReview`). Studio preferences, queue, visits, conversations and summaries of finished reviews are under `studio` inside the selected workspace. Run data is under `powerreviewer\runs`.

## Building from the repository

Use Windows x64, Git, .NET SDK 10 or later with .NET 10 support, Node 22+ with npm, and PowerShell 7.4+. The WPF project restores the locked web dependencies and bundles them locally. The package script also restores the WiX SDK as a build dependency. From the repository root:

```powershell
dotnet build studio/PowerReviewer.Studio.slnx -c Release -warnaserror
dotnet run --project studio/src/PowerReviewer.Studio -c Release --no-build
python -m pip install playwright==1.58.0
python tests/studio_contract.py --browser
python tests/studio_workbench.py
python tests/studio_annotations.py
python tests/studio_navigation.py
python tests/studio_activity.py
python tests/studio_thread.py
python tests/studio_attention.py
python tests/studio_stream.py
python tests/studio_changes.py
python tests/studio_policy.py --browser
python tests/studio_triage.py
python tests/studio_questions.py --browser
python tests/studio_conversations.py --browser
python tests/studio_writing.py --browser
python tests/studio_discussions.py
python tests/studio_tracked.py
python tests/studio_catchup.py
pwsh -NoProfile -File tests/studio_publish.ps1
pwsh -File studio/Publish.ps1 -SmokeTest
```

The contract uses installed Edge, a temporary Git repository, synthetic Azure discussions, a test agent, test MCP and real checks in C#, PowerShell, Python and JavaScript. It intercepts publication and votes. Omit `--browser` to run just the bridge checks. If a Python Playwright distribution is missing its driver executable, set `$env:PLAYWRIGHT_NODEJS_PATH=(Get-Command node).Source` before testing. `Publish.ps1` builds the self-contained app, ZIP and MSI from scratch in your temporary folder, compares every copied file, and only then replaces the release in `studio/artifacts`. Use `-PortableOnly` for just the app and ZIP. `-SmokeTest` extracts the packages, verifies versions and files, and launches each native app against disposable data. The MSI test uses administrative extraction, not an installed registration.
