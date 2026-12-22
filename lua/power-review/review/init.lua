--- PowerReview.nvim review lifecycle coordinator
--- Orchestrates the review flow by delegating to the CLI tool.
--- The CLI handles: URL parsing, auth, provider API calls, git setup, session persistence.
--- This module handles: Neovim UI coordination, worktree navigation, session state in Lua.
local M = {}

local log = require("power-review.utils.log")
local cli = require("power-review.cli")
local config = require("power-review.config")
local watcher = require("power-review.watcher")
local progress = require("power-review.progress")

--- Prompt for a URL, or offer a session picker if sessions exist, then open/resume.
--- Shared by the :PowerReview open command and the open_review keymap.
---@param url? string Optional PR URL (skips picker/prompt if provided)
---@param callback fun(err?: string, session?: PowerReview.ReviewSession)
function M.open_or_resume(url, callback)
  -- If a URL was provided directly, start immediately
  if url and url ~= "" then
    M.start_review(url, callback)
    return
  end

  local store = require("power-review.store")

  local function prompt_for_url()
    vim.ui.input({ prompt = "PR URL: " }, function(input_url)
      if input_url and input_url ~= "" then
        M.start_review(input_url, callback)
      end
    end)
  end

  store.list_async(function(sessions)
    if #sessions == 0 then
      prompt_for_url()
      return
    end

    local choices = { { id = "__new__", label = " Enter a new PR URL..." } }
    for _, s in ipairs(sessions) do
      table.insert(choices, s)
    end

    vim.ui.select(choices, {
      prompt = "Select review session or start new:",
      format_item = function(item)
        if item.id == "__new__" then
          return item.label
        end
        return string.format(
          "[%s] PR #%d: %s (%d drafts)",
          item.provider_type,
          item.pr_id,
          item.pr_title,
          item.draft_count
        )
      end,
    }, function(selected)
      if not selected then
        return
      end
      if selected.id == "__new__" then
        prompt_for_url()
        return
      end
      M.resume_session(selected.id, callback)
    end)
  end)
end

--- Start a new review from a PR URL.
--- Delegates to `powerreview open --pr-url <url>` which handles auth, API, git, and session.
---@param pr_url string The PR URL
---@param callback fun(err?: string, session?: PowerReview.ReviewSession)
function M.start_review(pr_url, callback)
  log.info("Starting review for: %s", pr_url)

  local handle = progress.start("Opening review...")

  cli.open(pr_url, nil, function(err, session)
    if err then
      progress.fail(handle, "Failed to open review")
      callback("CLI: " .. err)
      return
    end

    -- Set as current session
    local active = require("power-review").get_current_session()
    if active and active.id ~= session.id then
      vim.cmd("tabnew")
    end
    local pr_mod = require("power-review")
    pr_mod._set_current_session(session)

    -- Navigate to worktree if applicable
    M._navigate_to_review(session)

    -- Start file watcher for external changes (e.g., AI agents via MCP)
    M._start_watcher(session)

    -- Refresh UI
    require("power-review.ui").refresh_neotree()

    local action = session._open_action == "refreshed" and "refreshed" or "opened"
    progress.done(handle, string.format("Review %s: PR #%d", action, session.pr_id))
    log.info(
      "Review session started: %s (PR #%d: %s) - %d remote threads",
      session.id,
      session.pr_id,
      session.pr_title,
      #(session.threads or {})
    )
    callback(nil, session)
  end)
end

--- Resume a saved review session.
--- Loads the session from CLI and sets it as current.
---@param session_id_or_url string Session ID or PR URL
---@param callback fun(err?: string, session?: PowerReview.ReviewSession)
function M.resume_session(session_id_or_url, callback)
  -- We need to figure out the PR URL from the session.
  -- First, try to load session list and find the matching one.
  cli.list_sessions_async(function(list_err, summaries)
    if list_err then
      callback("Failed to list sessions: " .. list_err)
      return
    end

    local pr_url = nil
    for _, s in ipairs(summaries or {}) do
      if s.id == session_id_or_url then
        pr_url = s.pr_url
        break
      end
    end

    if not pr_url then
      -- Maybe it's already a URL
      pr_url = session_id_or_url
    end

    -- Use open to re-fetch and resume (CLI handles existing session merging)
    cli.open(pr_url, nil, function(err, session)
      if err then
        callback("Resume failed: " .. err)
        return
      end

      -- Set as current session
      local active = require("power-review").get_current_session()
      if active and active.id ~= session.id then
        vim.cmd("tabnew")
      end
      local pr_mod = require("power-review")
      pr_mod._set_current_session(session)

      -- Navigate to worktree if applicable
      M._navigate_to_review(session)

      -- Start file watcher for external changes (e.g., AI agents via MCP)
      M._start_watcher(session)

      -- Refresh UI
      require("power-review.ui").refresh_neotree()

      log.info("Resumed session: %s (PR #%d: %s)", session.id, session.pr_id, session.pr_title)
      callback(nil, session)
    end)
  end)
end

--- Close the current review session.
---@param callback fun(err?: string)
function M.close_review(callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()

  if not session then
    callback("No active review session")
    return
  end

  local state = require("power-review.tabs").current()
  if require("power-review.reviewer").modified(session) then
    return callback("Save or discard unsaved playground changes before closing this review")
  end
  require("power-review.workspace").remember(session)
  -- Teardown UI
  local ui = require("power-review.ui")
  pcall(ui.teardown_all)

  -- Stop file watcher
  watcher.stop()
  if state.previous_cwd and vim.fn.isdirectory(state.previous_cwd) == 1 then
    vim.cmd("tcd " .. vim.fn.fnameescape(state.previous_cwd))
  end

  -- Tell CLI to close (handles git cleanup)
  cli.close(session.pr_url, function(err)
    if err then
      M._start_watcher(session)
      callback(err)
      return
    end

    pr_mod._set_current_session(nil)
    state.previous_cwd = nil
    log.info("Review session closed: %s", session.id)
    callback(nil)
  end)
end

--- Refresh the current session (re-fetch from remote without re-opening).
---@param callback fun(err?: string)
function M.refresh_session(callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()

  if not session then
    callback("No active review session")
    return
  end

  local handle = progress.start("Refreshing session...")

  cli.refresh(session.pr_url, function(err, refreshed)
    if err then
      progress.fail(handle, "Refresh failed")
      callback("Refresh failed: " .. err)
      return
    end

    pr_mod._set_current_session(refreshed)

    -- Refresh UI
    require("power-review.ui.signs").refresh()
    require("power-review.ui").refresh_neotree()
    local comments_panel = require("power-review.ui.comments_panel")
    if comments_panel.is_visible() then
      comments_panel.refresh(refreshed)
    end

    progress.done(handle, "Session refreshed")
    log.info("Session refreshed: %d files, %d remote threads", #refreshed.files, #(refreshed.threads or {}))
    callback(nil)
  end)
end

--- Submit all pending draft comments.
---@param session PowerReview.ReviewSession
---@param callback fun(err?: string, result?: PowerReview.SubmitResult)
---@param progress_cb? fun(status: string, pending_count: number)
function M.submit_pending(session, callback, progress_cb, ids)
  local pending_count = 0
  for _, a in ipairs(session.draft_operations or {}) do
    if a.status == "pending" then
      pending_count = pending_count + 1
    end
  end

  if pending_count == 0 then
    callback("No pending drafts or actions to submit")
    return
  end

  -- The CLI handles submission atomically; report start/finish, not per-draft
  if progress_cb then
    progress_cb("submitting", pending_count)
  end

  cli.submit(session.pr_url, function(err, result)
    if err then
      callback(err)
      return
    end

    M.reload_async(session.pr_url, function()
      callback(nil, result)
    end)
  end, ids, session.revision)
end

--- Retry failed submissions (re-submit all pending).
---@param session PowerReview.ReviewSession
---@param failed_drafts table[]
---@param callback fun(err?: string, result?: PowerReview.SubmitResult)
function M.retry_failed_submissions(session, failed_drafts, callback)
  local ids = {}
  for _, failure in ipairs(failed_drafts) do
    if failure.operation_id then
      table.insert(ids, failure.operation_id)
    end
  end
  if #ids == 0 then
    callback("No failed operation IDs")
    return
  end
  M.submit_pending(session, callback, nil, ids)
end

--- Set the review vote.
---@param session PowerReview.ReviewSession
---@param vote PowerReview.ReviewVote
---@param callback fun(err?: string, ok?: boolean)
function M.set_vote(session, vote, callback)
  local vote_str = cli.vote_value_to_string(vote)

  cli.vote(session.pr_url, vote_str, function(err)
    if err then
      callback("Failed to set vote: " .. err)
      return
    end

    M.reload_async(session.pr_url, function()
      callback(nil, true)
    end)
  end)
end

--- Sync remote comment threads.
---@param callback fun(err?: string, thread_count?: number)
function M.sync_threads(callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()

  if not session then
    callback("No active review session")
    return
  end

  local handle = progress.start("Syncing threads...")

  cli.sync(session.pr_url, function(err, result)
    if err then
      progress.fail(handle, "Sync failed")
      callback("Failed to sync threads: " .. err)
      return
    end

    local thread_count = result and result.thread_count or 0

    if result and result.warning then
      vim.notify(result.warning, vim.log.levels.WARN)
    end

    -- Check if a new iteration was detected during sync
    if result and result.iteration_check and result.iteration_check.has_new_iteration then
      local ic = result.iteration_check
      local changed_count = ic.changed_files and #ic.changed_files or 0
      local msg = string.format(
        "New iteration detected (#%s -> #%s). %d file(s) have new changes.",
        tostring(ic.old_iteration_id or "?"),
        tostring(ic.new_iteration_id or "?"),
        changed_count
      )
      vim.notify(msg, vim.log.levels.INFO, { title = "PowerReview" })
      -- Refresh file panels to show updated review indicators
      require("power-review.ui").refresh_neotree()
    end

    log.info("Synced %d remote thread(s)", thread_count)
    progress.done(handle, string.format("Synced %d thread(s)", thread_count))
    require("power-review.notifications").sync_complete(thread_count)
    M.reload_async(session.pr_url, function(reload_err)
      callback(reload_err, thread_count)
    end)
  end)
end

--- Get all comment threads (remote + local drafts formatted as threads).
---@param session PowerReview.ReviewSession
---@return table threads
function M.get_all_threads(session)
  local threads = {}

  -- 1. Remote threads from session cache
  for _, thread in ipairs(session.threads or {}) do
    table.insert(threads, {
      type = "remote",
      id = thread.id,
      file_path = thread.file_path,
      line_start = thread.line_start,
      line_end = thread.line_end,
      left_line_start = thread.left_line_start,
      left_line_end = thread.left_line_end,
      col_start = thread.col_start,
      col_end = thread.col_end,
      status = thread.status,
      comments = thread.comments or {},
      is_deleted = thread.is_deleted,
    })
  end

  -- 2. Local drafts grouped by file:line as pseudo-threads
  local drafts_by_file = {}
  for _, draft in ipairs(session.drafts or {}) do
    local key = (draft.file_path or "") .. ":" .. tostring(draft.line_start or 0)
    if not drafts_by_file[key] then
      drafts_by_file[key] = {
        file_path = draft.file_path,
        line_start = draft.line_start,
        drafts = {},
      }
    end
    table.insert(drafts_by_file[key].drafts, draft)
  end

  for _, group in pairs(drafts_by_file) do
    table.insert(threads, {
      type = "draft",
      file_path = group.file_path,
      line_start = group.line_start,
      drafts = group.drafts,
    })
  end

  return threads
end

--- Get threads for a specific file.
---@param session PowerReview.ReviewSession
---@param file_path string
---@return table threads
function M.get_threads_for_file(session, file_path)
  local helpers = require("power-review.session_helpers")
  return M.get_all_threads({
    threads = helpers.get_threads_for_file(session, file_path),
    drafts = helpers.get_drafts_for_file(session, file_path),
  })
end

--- Get structured file diff data from the CLI.
---@param session PowerReview.ReviewSession
---@param file_path string
---@return table|nil diff_info, string|nil error
function M.get_file_diff(session, file_path)
  return cli.get_file_diff(session.pr_url, file_path)
end

--- Get file diff patch text from the CLI.
---@param session PowerReview.ReviewSession
---@param file_path string
---@return string|nil diff, string|nil error
function M.get_file_diff_text(session, file_path)
  local diff_info, err = M.get_file_diff(session, file_path)
  if err then
    return nil, err
  end
  return diff_info and diff_info.diff or nil, nil
end

-- ===== Iteration tracking =====

--- Mark a file as reviewed in the current session.
--- Updates the session via CLI and refreshes all file list UIs.
---@param file_path string Relative file path
---@param callback fun(err?: string)
function M.mark_reviewed(file_path, callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  cli.mark_reviewed_async(session.pr_url, file_path, function(err, _result)
    if err then
      callback("Failed to mark reviewed: " .. err)
      return
    end

    M.reload_async(session.pr_url, callback)
  end)
end

--- Unmark a file as reviewed (remove its reviewed status).
---@param file_path string Relative file path
---@param callback fun(err?: string)
function M.unmark_reviewed(file_path, callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  cli.unmark_reviewed_async(session.pr_url, file_path, function(err, _result)
    if err then
      callback("Failed to unmark reviewed: " .. err)
      return
    end

    M.reload_async(session.pr_url, callback)
  end)
end

--- Toggle the reviewed status of a file.
--- If currently reviewed, unmarks it. If not reviewed, marks it.
---@param file_path string Relative file path
---@param callback fun(err?: string)
function M.toggle_reviewed(file_path, callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  local helpers = require("power-review.session_helpers")
  if helpers.is_file_reviewed(session, file_path) then
    M.unmark_reviewed(file_path, callback)
  else
    M.mark_reviewed(file_path, callback)
  end
end

--- Mark all changed files as reviewed.
---@param callback fun(err?: string)
function M.mark_all_reviewed(callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  cli.mark_all_reviewed_async(session.pr_url, function(err, _result)
    if err then
      callback("Failed to mark all reviewed: " .. err)
      return
    end

    M.reload_async(session.pr_url, callback)
  end)
end

--- Check for new iterations from the remote provider.
--- If a new iteration is detected, the CLI applies smart reset automatically.
---@param callback fun(err?: string, result?: table)
function M.check_iteration(callback)
  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  cli.check_iteration(session.pr_url, function(err, result)
    if err then
      callback("Failed to check iteration: " .. err)
      return
    end

    if result and result.has_new_iteration then
      local changed_count = result.changed_files and #result.changed_files or 0
      local msg = string.format(
        "New iteration detected (#%s -> #%s). %d file(s) have new changes.",
        tostring(result.old_iteration_id or "?"),
        tostring(result.new_iteration_id or "?"),
        changed_count
      )
      vim.notify(msg, vim.log.levels.INFO, { title = "PowerReview" })
    else
      vim.notify("No new iterations detected.", vim.log.levels.INFO, { title = "PowerReview" })
    end

    log.info("Iteration check complete: has_new=%s", tostring(result and result.has_new_iteration or false))
    M.reload_async(session.pr_url, function(reload_err)
      callback(reload_err, result)
    end)
  end)
end

--- Open an iteration diff view for a specific file.
--- Shows what changed between the last reviewed iteration and the current one.
---@param file_path string Relative file path
---@param callback? fun(err?: string)
function M.iteration_diff(file_path, callback)
  callback = callback or function() end

  local pr_mod = require("power-review")
  local session = pr_mod.get_current_session()
  if not session then
    callback("No active review session")
    return
  end

  require("power-review.ui.diff").open_file(session, file_path, callback, { since = true })
end

-- ===== Internal helpers =====

--- Navigate to the review location (worktree or repo root).
---@param session PowerReview.ReviewSession
function M._navigate_to_review(session)
  local state = require("power-review.tabs").current()
  state.previous_cwd = state.previous_cwd or vim.fn.getcwd()
  if session.git_warning then
    vim.notify(session.git_warning, vim.log.levels.WARN)
  end
  require("power-review.workspace").restore(session)
  if session.worktree_path and vim.fn.isdirectory(session.worktree_path) == 1 then
    vim.cmd("tcd " .. vim.fn.fnameescape(session.worktree_path))
    log.info("Working directory set to worktree: %s", session.worktree_path)
  elseif session.repo_path and vim.fn.isdirectory(session.repo_path) == 1 then
    vim.cmd("tcd " .. vim.fn.fnameescape(session.repo_path))
  end
end

function M.reload_async(pr_url, callback)
  watcher.reload(pr_url, callback)
end

--- Reload the current session from CLI after a mutation.
--- If `mutation_result` contains a `session` field (returned by some CLI mutations),
--- uses that directly instead of spawning a new CLI process.
---@param pr_url string
---@param mutation_result? table Optional result from the mutation that may contain updated session data
function M._reload_current_session(pr_url, mutation_result)
  -- If the mutation response includes updated session data, use it directly
  if mutation_result and mutation_result.session then
    local updated = cli.adapt_session(mutation_result.session)
    local pr_mod = require("power-review")
    pr_mod._set_current_session(updated)
    return
  end

  -- Otherwise, fall back to a CLI reload
  local updated, err = cli.reload_session(pr_url)
  if updated then
    local pr_mod = require("power-review")
    pr_mod._set_current_session(updated)
  else
    log.warn("Failed to reload session after mutation: %s", err or "unknown")
  end
end

--- Start the session file watcher for a session.
--- Uses the session_file_path returned by the CLI open command, or falls back
--- to querying it via the standalone `session --path-only` command.
---@param session PowerReview.ReviewSession
function M._start_watcher(session)
  if not require("power-review.config").get().watcher.enabled then
    return
  end
  local session_path = session._session_file_path
  if not session_path then
    return cli.run_async({ "session", "--pr-url", session.pr_url, "--path-only" }, function(err, raw)
      if err or not raw.path then
        log.warn("Watcher: could not determine session file path: %s", err or "unknown")
        return
      end
      watcher.start(raw.path, session.pr_url)
      watcher._on_change(session.pr_url)
    end)
  end

  watcher.start(session_path, session.pr_url)
end

return M
