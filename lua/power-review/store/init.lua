--- PowerReview.nvim persistence store
--- Delegates all session persistence to the CLI tool.
--- The CLI stores sessions at $XDG_DATA_HOME/PowerReview/sessions/ (v3 format).
local M = {}

local cli = require("power-review.cli")
local log = require("power-review.utils.log")

local function busy(id)
  local reviewer = package.loaded["power-review.reviewer"]
  if reviewer and reviewer.unsaved(id) then
    local message = "Save or discard unsaved playground changes first"
    log.error(message)
    return message
  end
end

--- Save is a no-op: the CLI handles persistence on every mutation.
---@param _session PowerReview.ReviewSession
---@return boolean success, string|nil error
function M.save(_session)
  -- The CLI persists session state automatically on every command.
  -- No Lua-side save needed.
  return true, nil
end

--- Load a review session by PR URL (delegates to CLI).
---@param pr_url string The PR URL to load session for
---@return PowerReview.ReviewSession|nil session, string|nil error
function M.load(pr_url)
  return cli.get_session_sync(pr_url)
end

--- Delete a review session (delegates to CLI).
---@param session_id string Session identifier
---@return boolean success, string|nil error
function M.delete(session_id)
  local err = busy(session_id)
  if err then
    return false, err
  end
  return cli.delete_session(session_id)
end

function M.delete_async(session_id, callback)
  if busy(session_id) then
    return
  end
  cli.run_async({ "sessions", "delete", "--session-id", session_id }, function(err, result)
    if err or not result.deleted then
      log.error("Failed to delete session: %s", err or "session not found")
      return
    end
    log.info("Session deleted: %s", session_id)
    if callback then
      callback()
    end
  end)
end

--- List all saved review sessions (returns summaries).
---@return PowerReview.SessionSummary[]
function M.list()
  local summaries, err = cli.list_sessions()
  if err then
    log.warn("Failed to list sessions: %s", err)
    return {}
  end
  return summaries or {}
end

--- List all saved review sessions asynchronously.
---@param callback fun(sessions: PowerReview.SessionSummary[])
function M.list_async(callback)
  cli.list_sessions_async(function(err, summaries)
    if err then
      log.warn("Failed to list sessions: %s", err)
      callback({})
      return
    end
    callback(summaries or {})
  end)
end

--- Delete all saved sessions.
function M.clean()
  if busy() then
    return
  end
  local count, err = cli.clean_sessions()
  if err then
    log.error("Failed to clean sessions: %s", err)
    return
  end
  log.info("Deleted %d session(s)", count or 0)
end

return M
