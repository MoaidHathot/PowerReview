local M = {}
local tabs = require("power-review.tabs")
local config = require("power-review.config")
local cli = require("power-review.cli")
local log = require("power-review.utils.log")
local uv = vim.uv or vim.loop

function M.render(state, paths)
  if state ~= tabs.current() or not state.session then
    return
  end
  local session = state.session
  require("power-review.ui").refresh_neotree(paths)
  local cockpit = package.loaded["power-review.ui.cockpit"]
  if cockpit then
    cockpit.refresh(state)
  end
  for _, name in ipairs({ "drafts" }) do
    local panel = package.loaded["power-review.ui." .. name]
    if panel and panel.is_visible() then
      panel.refresh(session)
    end
  end
  vim.cmd("redrawstatus")
end

local function count_ai(session)
  local count = 0
  for _, op in ipairs(session.draft_operations or {}) do
    if op.author == "ai" and op.status == "draft" then
      count = count + 1
    end
  end
  return count
end

local function notify(current, updated)
  local notifications = require("power-review.notifications")
  notifications.watcher_update(updated)
  local before, after = count_ai(current), count_ai(updated)
  if before ~= after then
    notifications.ai_drafts_changed(before, after)
  end
  local d = updated.last_deltas
  if d and d.computed_at ~= (current.last_deltas or {}).computed_at then
    notifications.replies_to_me(#(d.reply_to_ai or {}), #(d.reply_to_human or {}))
    notifications.replies_to_others(#(d.reply_in_others_thread or {}), #(d.new_thread_others or {}))
  end
end

-- Merge explicit reloads with a pending directory event. Changes arriving
-- during a read require one trailing read, not one read per notification.
local function reload(state, request)
  local current = state.session
  if state.disposed or not current or current.pr_url ~= request.url or state.reload ~= request then
    return
  end
  local callbacks = request.callbacks
  request.callbacks, request.running, request.again = {}, true, false
  if state.watch then
    state.watch.timer:stop()
  end
  local function complete(err, updated, paths)
    if state.reload ~= request or state.disposed then
      return
    end
    if
      state.session == current
      and updated
      and updated ~= current
      and updated.id == current.id
      and updated.workspace == current.workspace
    then
      updated._session_file_path = current._session_file_path
      state.session = updated
      M.render(state, paths)
      if #callbacks == 0 then
        notify(current, updated)
      end
    end
    if err and #callbacks == 0 then
      log.warn("Watcher: %s", err)
    end
    if request.again then
      vim.schedule(function()
        reload(state, request)
      end)
    else
      state.reload = nil
    end
    for _, cb in ipairs(callbacks) do
      cb(err)
    end
  end
  local function read(incremental)
    local args = { "session", "--pr-url", request.url }
    if incremental then
      vim.list_extend(
        args,
        { "--since-revision", tostring(current.revision), "--if-modified-since", current.updated_at }
      )
    end
    cli.run_async(args, function(err, raw)
      if err then
        return complete(err)
      end
      if raw.found == false then
        return complete("Session not found")
      end
      if not incremental then
        return complete(nil, cli.adapt_session(raw))
      end
      local updated, paths = require("power-review.session_update")(current, raw)
      if not updated then
        return read(false)
      end
      complete(nil, updated, paths)
    end, { background = true, workspace = current.workspace or state.workspace or "" })
  end
  read(config.get().cli.structured and current.revision and current.updated_at)
end

function M.reload(url, callback, state)
  state = state or tabs.current()
  if state.disposed or not state.session or state.session.pr_url ~= url then
    if callback then
      callback("Review has changed")
    end
    return
  end
  local request = state.reload
  if not request or request.url ~= url then
    request = { url = url, callbacks = {} }
    state.reload = request
    vim.schedule(function()
      reload(state, request)
    end)
  elseif request.running then
    request.again = true
  end
  if callback then
    table.insert(request.callbacks, tabs.bind(callback))
  end
end

function M._on_change(url, state)
  M.reload(url, nil, state)
end

function M.stop(state)
  state = state or tabs.current()
  state.reload = nil
  local watch = state.watch
  if not watch then
    return
  end
  state.watch = nil
  for _, key in ipairs({ "timer", "event", "poll" }) do
    local handle = watch[key]
    if handle and not handle:is_closing() then
      handle:stop()
      handle:close()
    end
  end
end

function M.start(path, url)
  local state = tabs.current()
  M.stop(state)
  local cfg = config.get().watcher
  if not cfg.enabled then
    return
  end
  local watch = { path = path, event = uv.new_fs_event(), timer = uv.new_timer() }
  state.watch = watch
  local name = vim.fs.basename(path)
  -- File.Replace changes the inode. Observe the containing directory so the
  -- second, third, ... atomic write still reaches the same listener.
  local ok, err = watch.event:start(vim.fs.dirname(path), {}, function(fs_err, changed)
    if fs_err or state.watch ~= watch or (changed and changed ~= name) then
      return
    end
    watch.timer:start(
      cfg.debounce_ms,
      0,
      vim.schedule_wrap(function()
        if state.watch == watch then
          M._on_change(url, state)
        end
      end)
    )
  end)
  if not ok then
    M.stop(state)
    log.warn("Watcher: %s", err)
    return
  end
  if (cfg.sync_seconds or 0) > 0 and not state.session.local_review then
    watch.poll = uv.new_timer()
    local interval = math.max(15, cfg.sync_seconds) * 1000
    watch.poll:start(
      interval,
      interval,
      vim.schedule_wrap(function()
        if watch.syncing or state.watch ~= watch then
          return
        end
        watch.syncing = true
        cli.run_async({ "sync", "--pr-url", url }, function(failure)
          watch.syncing = false
          if failure then
            log.warn("Background sync: %s", failure)
          end
        end, { background = true, workspace = state.workspace or "", timeout = config.get().cli.timeouts.sync })
      end)
    )
  end
end

function M.is_active()
  return tabs.current().watch ~= nil
end
function M.get_watched_path()
  return (tabs.current().watch or {}).path
end

return M
