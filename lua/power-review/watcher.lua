local M = {}
local tabs = require("power-review.tabs")
local config = require("power-review.config")
local cli = require("power-review.cli")
local log = require("power-review.utils.log")
local uv = vim.uv or vim.loop

function M.render(state)
  if state ~= tabs.current() or not state.session then
    return
  end
  local session = state.session
  require("power-review.ui").refresh_neotree()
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

function M._on_change(url, state)
  state = state or tabs.current()
  local current = state.session
  if state.disposed or not current or current.pr_url ~= url then
    return
  end
  local args = { "session", "--pr-url", url, "--if-modified-since", current.updated_at }
  cli.run_async(args, function(err, raw)
    if err then
      log.warn("Watcher: %s", err)
      return
    end
    if raw.found == false or state.disposed or not state.session or state.session.id ~= raw.id then
      return
    end
    if raw.revision and raw.revision <= (state.session.revision or 0) then
      return
    end
    local updated = cli.adapt_session(raw)
    state.session = updated
    M.render(state)
    local notifications = require("power-review.notifications")
    notifications.watcher_update(updated)
    if count_ai(current) ~= count_ai(updated) then
      notifications.ai_drafts_changed(count_ai(current), count_ai(updated))
    end
    local d = updated.last_deltas
    if d and d.computed_at ~= (current.last_deltas or {}).computed_at then
      notifications.replies_to_me(#(d.reply_to_ai or {}), #(d.reply_to_human or {}))
      notifications.replies_to_others(#(d.reply_in_others_thread or {}), #(d.new_thread_others or {}))
    end
  end, { background = true })
end

function M.stop(state)
  state = state or tabs.current()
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
        end, { background = true, timeout = config.get().cli.timeouts.sync })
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
