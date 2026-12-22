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
