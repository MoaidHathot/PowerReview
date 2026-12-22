# PowerReviewer Studio

PowerReviewer Studio is the Windows client for PowerReview and PowerReviewer. Open an Azure Repos pull request, a local Git snapshot or a document, review it alongside your agents, and decide which drafts to publish.

## Install and start

On Windows x64, run **PowerReviewer-Studio-win-x64.msi**, then open **PowerReviewer Studio** from Start. The per-user installation goes under `%LOCALAPPDATA%\Programs\PowerReviewer Studio`. Updates use the same installer. Remove the app through **Settings → Apps**. Reviews, workspaces, and dotfiles live outside the installation directory.

For a portable copy, extract **PowerReviewer-Studio-win-x64.zip** and run `PowerReviewer.Studio.exe` in the extracted directory. Keep its companion files together. Both distributions include the .NET runtime and the UI. They use the [Evergreen WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/), included with current Windows installations. There is no local HTTP server. Node and npm are build tools, not prerequisites for the desktop interface.

| To use | Set up |
| --- | --- |
| Local text or Markdown notes | Open the app and press **Ctrl+K**. No login or Git checkout is needed. |
| Git comparisons and repository search | Install Git. Select a repository folder or configure a checkout in PowerReview. |
| Azure Repos | Use the same identity and `powerreview.json` as PowerReview. The usual setup is [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli-windows) and `az login`. Server collections require an explicit Azure profile. |
| PowerReviewer | Install and sign into [Copilot CLI](https://docs.github.com/copilot/how-tos/copilot-cli/set-up-copilot-cli/install-copilot-cli) (`copilot login`), or configure a trusted agent process. `COPILOT_CLI_PATH` or a profile's `copilot_path` can specify an executable outside PATH. |
| Optional research sources | Configure the sources in your global OpenCode settings and open **Connections**. Local servers also need their commands and dependencies on this machine. |

## Your first review

1. **Inbox** shows assignments, mentions, replies and changed reviews. Click a count to filter; select reviews using the checkboxes to queue a batch. **My pull requests** includes your own work. **Review history** includes previously opened and merged PRs. **Saved** is your bookmark list. The workspace selector at the top left switches data stores.
2. Press **Ctrl+K** to paste an Azure PR URL or number (with optional `#`). Specify the organization for an ambiguous number. **Queue instead** schedules it without entering the review. For a private review, pick a file or choose staged files, the working tree, a commit or a branch/range. A working-tree review uses a temporary index; it doesn't stage edits. A range compares the merge base of the two refs with the selected head.
3. In **Changes**, use **To** to see the files at one iteration. Pick an earlier **From** to compare two iterations. For example, **Base → v5** shows the PR at v5, **v5 → v6** shows the changes since v5. **Return to latest** restores the current diff. Review progress and publication belong to the current PR. Use the letter next to a file to mark it reviewed. Drag the pane edges to resize them; double-click to reset.
4. Use the editor toolbar for **Side by side**, **Inline**, **Code**, wrapping and folding. Select a range or click a line number to comment or ask about it. Markdown adds **Rendered** and **Raw + rendered**. Annotations share the same source positions. Tables, tasks, quotes, fenced code and local raster images are supported. HTML is treated as text. Hosted images open on demand as links; relative images are read from the pinned repository or from under the document folder. Local articles are limited to 4 MB.
5. **Discuss** brings together published threads and the selected PowerReview workspace's drafts, regardless of workflow. Filter by **To me**, **Other replies**, **My resolved**, **Won’t fix**, or file. The arrows jump between comments. Drag a card by its grip to keep it over the code. Its marker and return control stay behind. **Reset layout** is visual only. **Details** includes the PR description, linked work items, reviewers, checks, workflow assessments, discarded drafts and timeline.
6. **Approve** on a draft marks it ready locally. **Edited** shows the original and subsequent wording. **Unapprove** returns an approved item to editing. A reply, like/unlike, or thread status change is also a draft. For an outdated draft select the current passage to re-anchor and review it again. **Submit review** lets you approve drafts and select the exact items to publish. **Vote** is independent, with approve, approve with suggestions, wait for author, reject and reset. Review the selected PR before confirming either operation.
7. The back arrow exits the review and keeps saved drafts. The bookmark saves a session for later. The trash button in the list removes a local session after confirmation, including Studio notes and conversations, and follows PowerReview's cleanup rules. Original files, published threads and separate PowerReviewer investigation records are retained. Local reviews have no publication or voting controls.

## Working with PowerReviewer

Choose **Run review** or the sparkle button in a list. Use repository rules or select a profile, planning mode, specialist, model, reasoning effort and delivery mode. A collaborative review can produce local drafts or just an assessment. Report-only and independent reviews appear under **Agent**. Independent reviews skip reconciliation with other reviewers. A completed collaborative baseline can be used to re-review subsequent changes. The **Review queue** processes different subjects concurrently and serializes work on the same subject within the workspace. Cancel, retry or open a review while other work proceeds. Keep Studio open for background work. Waiting jobs are persisted. Review interrupted work before retrying it.

Open **Agent** to select a run, inspect findings and evidence, and rate individual findings. To revisit a pre-existing evaluation, select its workspace, then **Review history → PR → Agent**. **Evidence** shows the relevant source passages, links and locators, tool results, screenshots, recorded experiments and any supplied tables or bar charts. A recording timestamp or page heading is shown when an exact deep link isn't available.

Use **Ask PowerReviewer**, **Ask** on a comment, or **Ask** on selected text. Each has a private conversation. Try “Check this against the caller, then ask the tests specialist for an independent opinion” or “Rewrite this as a short question without dropping the failure case.” For a PowerReviewer finding or linked draft, **Original** uses its captured subject and originating role in a new assignment. External authors without a matching PowerReviewer run can be discussed with a configured agent. Preview a proposed rewrite and apply it explicitly. The conversation itself is never a public Azure reply.

Studio provides `quick` (whole-subject pass), `local-csharp` (scratch `Program.cs` via `dotnet run --file`, requires .NET SDK 10+) and, when `test_command` is set, `project-tests`. Named profiles in `powerreviewer.json` take precedence. Choose an experiment-enabled profile in review or chat before asking for a measurement. **Local experiment profiles execute code as your user**, in a temporary directory, not a security sandbox. Use them only with trusted inputs. Container-backed recipes can be configured in PowerReviewer.

## Configuration and connections

Studio looks for `studio.json` beside `powerreview.json` and `powerreviewer.json` in `%XDG_CONFIG_HOME%\PowerReview` or `%APPDATA%\PowerReview`. No Studio file is required. Copy `studio.example.json` there if you want to set defaults. `--config <file>` or `POWERREVIEW_STUDIO_CONFIG` selects another Studio file. `--workspace <name>` selects a workspace. For example:

```powershell
.\PowerReviewer.Studio.exe --workspace posture-quality-1222
```

- `projects`: Azure `organization/project` strings or `https://server/collection/project`. Empty uses PowerReview profiles, subscriptions and existing sessions. Add a project in Preferences if your inbox is empty on a new machine.
- `repositories`: PowerReview repository keys to checkout paths. Optional `reviewer_config` and `open_code_config` select explicit files. Paths in `studio.json` are relative to its directory.
- `refresh_minutes`: 0 for manual refresh or up to 1440. **F5** refreshes the visible inbox or review. `concurrency`: 1–12 simultaneous subjects per workspace. `theme`: `light` or `dark`. Preferences saved in the UI override these defaults per workspace.
- `connections`: allowed OpenCode sources. The global `opencode/opencode.json` (or `.jsonc`) is read under `XDG_CONFIG_HOME` or `~/.config`; `POWERREVIEWER_OPENCODE_CONFIG` can override it. Studio reads the V2 `mcp.servers` definitions, supports `{env:NAME}`, and does not load a PR checkout's connector configuration. A reviewer's `open_code_servers` can further limit the selection. `[]` disables imported tools.

Studio has its own enablement and sign-in. In **Connections** choose sources, use **Sign in** to authorize the Microsoft services (calendar, enghub, m365-copilot, mail, me, teams, workiq-remote), and **Test** for zakira-recall and zakira-replay. This works independently of OpenCode's `disabled` flag and credential store. The Entra definitions need a public client, loopback redirect, scope, authority metadata URL and the tenant environment variables in your global configuration. Windows protects the separate MSAL cache. The configured Zakira commands may require `dnx`, their own media/browser dependencies, and a Node executable on PATH if their Playwright driver has no embedded Node.

Agents see a filtered research catalog. Tool observations from imported sources are marked private and findings based on them are withheld from automatic draft delivery. **Private** means excluded from automatic publication, not offline: requests can send review context to your configured model and selected services. Check proposed wording before posting. Session files, private chats, snapshots, and run evidence may include sensitive content. They use the PowerReview data directory (`data_dir`, `%XDG_DATA_HOME%\PowerReview`, or `%LOCALAPPDATA%\PowerReview`). Studio preferences, queue, visits and conversations are under `studio` inside the selected workspace. Run data is under `powerreviewer\runs`.

## Building from the repository

Use Windows x64, Git, .NET SDK 10 or later with .NET 10 support, Node 22+ with npm, and PowerShell 7.4+. The WPF project restores the locked web dependencies and bundles them locally. The package script also restores the WiX SDK as a build dependency. From the repository root:

```powershell
dotnet build studio/PowerReviewer.Studio.slnx -c Release -warnaserror
dotnet run --project studio/src/PowerReviewer.Studio -c Release --no-build
python -m pip install playwright==1.58.0
python tests/studio_contract.py --browser
pwsh -File studio/Publish.ps1 -SmokeTest
```

The contract uses installed Edge, a temporary Git repository, synthetic Azure discussions, a test agent, test MCP and a real C# scratch experiment. It intercepts publication and votes. Omit `--browser` to run just the bridge checks. If a Python Playwright distribution is missing its driver executable, set `$env:PLAYWRIGHT_NODEJS_PATH=(Get-Command node).Source` before testing. `Publish.ps1` writes the self-contained app, ZIP and MSI to `studio/artifacts`. Use `-PortableOnly` for just the app and ZIP. `-SmokeTest` extracts the packages, verifies their files and launches each native app against disposable data. The MSI test uses administrative extraction, not an installed registration.
